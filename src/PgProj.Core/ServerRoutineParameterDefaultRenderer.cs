using System.Text.Json;
using Npgsql;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core;

/// <summary>
/// Gives routine parameters a <see cref="RoutineParameter.ServerRenderedDefault"/> (G-387). PostgreSQL stores a parameter's <c>DEFAULT</c> parsed and prints it
/// back its own way: <c>to_tsvector('app.cfg', 'a')</c> as <c>to_tsvector('app.cfg'::regconfig, 'a'::text)</c>, <c>lower('X' || 'Y')</c> as
/// <c>lower(('X' || 'Y'))</c>. So for each routine in both models with a default on either side, a temporary function with the same arguments and defaults
/// (an empty SQL body, no result) is created from each side's definition, in a transaction that is always rolled back, and each default is read back with
/// <c>pg_get_function_arg_default</c>. Rendering the live definition the same way, rather than taking the text <c>pg_get_functiondef</c> printed, makes both
/// sides come from one printer. Nothing is locked but the catalog rows of the temporary function.
/// </summary>
public sealed class ServerRoutineParameterDefaultRenderer
{
    /// <summary>How long each rendering waits for a lock (G-358): <c>--lock-timeout</c>, or <see cref="RenderingTransaction.DefaultLockTimeout"/>.</summary>
    public string LockTimeout { get; init; } = RenderingTransaction.DefaultLockTimeout;

    /// <summary>Where a rendering that gives up for a lock is recorded (G-358), for the run's warning; null records nothing.</summary>
    public RenderingLockWaits? LockWaits { get; init; }

    private readonly PgQueryParser _parser;

    public ServerRoutineParameterDefaultRenderer(PgQueryParser parser)
    {
        ArgumentNullException.ThrowIfNull(parser);
        _parser = parser;
    }

    /// <summary>
    /// Sets the renderings, and <see cref="RoutineSignature.HasServerRenderedDefaults"/>, on each function and procedure of <paramref name="projectModel"/> and
    /// its routine in <paramref name="liveModel"/> when the server renders both. A side the server cannot create (a default that uses an object the database does
    /// not have yet, a type this publish adds) leaves both without, and the defaults are compared in their canonical form.
    /// </summary>
    public async Task RenderAsync(NpgsqlConnection connection, DatabaseModel projectModel, DatabaseModel liveModel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(projectModel);
        ArgumentNullException.ThrowIfNull(liveModel);

        var functions = projectModel.Functions.Values
            .Where(function => liveModel.Functions.TryGetValue(function.Key, out var live) && IsCandidate(function.Signature, live.Signature))
            .OrderBy(static function => function.Key, StringComparer.Ordinal)
            .ToArray();
        var procedures = projectModel.Procedures.Values
            .Where(procedure => liveModel.Procedures.TryGetValue(procedure.Key, out var live) && IsCandidate(procedure.Signature, live.Signature))
            .OrderBy(static procedure => procedure.Key, StringComparer.Ordinal)
            .ToArray();

        if (functions.Length == 0 && procedures.Length == 0)
        {
            return;
        }

        var functionRenderings = new Dictionary<string, (RoutineSignature Project, RoutineSignature Live)>(SqlIdentifiers.NameComparer);
        var procedureRenderings = new Dictionary<string, (RoutineSignature Project, RoutineSignature Live)>(SqlIdentifiers.NameComparer);
        await using (var transaction = await RenderingTransaction.BeginAsync(connection, LockTimeout, cancellationToken))
        {
            try
            {
                var position = 0;
                foreach (var function in functions)
                {
                    if (await TryRenderBothAsync(connection, transaction, function.Signature!, liveModel.Functions[function.Key].Signature!, position++, Subject("function", function.SchemaName, function.Name), cancellationToken) is { } pair)
                    {
                        functionRenderings[function.Key] = pair;
                    }
                }

                foreach (var procedure in procedures)
                {
                    if (await TryRenderBothAsync(connection, transaction, procedure.Signature!, liveModel.Procedures[procedure.Key].Signature!, position++, Subject("procedure", procedure.SchemaName, procedure.Name), cancellationToken) is { } pair)
                    {
                        procedureRenderings[procedure.Key] = pair;
                    }
                }
            }
            finally
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }

        if (functionRenderings.Count > 0)
        {
            projectModel.Functions = projectModel.Functions.ToDictionary(
                static entry => entry.Key,
                entry => functionRenderings.TryGetValue(entry.Key, out var pair) ? entry.Value with { Signature = pair.Project } : entry.Value,
                SqlIdentifiers.NameComparer);
            liveModel.Functions = liveModel.Functions.ToDictionary(
                static entry => entry.Key,
                entry => functionRenderings.TryGetValue(entry.Key, out var pair) ? entry.Value with { Signature = pair.Live } : entry.Value,
                SqlIdentifiers.NameComparer);
        }

        if (procedureRenderings.Count > 0)
        {
            projectModel.Procedures = projectModel.Procedures.ToDictionary(
                static entry => entry.Key,
                entry => procedureRenderings.TryGetValue(entry.Key, out var pair) ? entry.Value with { Signature = pair.Project } : entry.Value,
                SqlIdentifiers.NameComparer);
            liveModel.Procedures = liveModel.Procedures.ToDictionary(
                static entry => entry.Key,
                entry => procedureRenderings.TryGetValue(entry.Key, out var pair) ? entry.Value with { Signature = pair.Live } : entry.Value,
                SqlIdentifiers.NameComparer);
        }
    }

    /// <summary>
    /// The arguments as a temporary function declares them: each argument (not an <c>OUT</c> parameter or a <c>RETURNS TABLE</c> column) with its name, its type
    /// as written, and its default as written; <c>VARIADIC</c> is kept, and <c>INOUT</c> is written as an input, since the function returns nothing.
    /// </summary>
    internal static string ArgumentsSql(RoutineSignature signature)
        => string.Join(", ", signature.Parameters.Where(static parameter => parameter.IsArgument).Select(static parameter =>
        {
            var mode = string.Equals(parameter.Mode, "VARIADIC", StringComparison.OrdinalIgnoreCase) ? "VARIADIC " : string.Empty;
            var name = string.IsNullOrWhiteSpace(parameter.Name) ? string.Empty : SqlIdentifiers.Quote(parameter.Name) + " ";
            var type = parameter.WrittenDataType ?? SqlIdentifiers.QuoteTypeName(parameter.DataType ?? "text");
            var defaultExpression = string.IsNullOrWhiteSpace(parameter.DefaultExpression) ? string.Empty : " DEFAULT " + parameter.DefaultExpression;
            return mode + name + type + defaultExpression;
        }));

    /// <summary>
    /// The arguments are project SQL placed in a temporary <c>CREATE FUNCTION</c>, so they must be that function's arguments and nothing else; PgQuery confirms
    /// that before anything is sent to the server.
    /// </summary>
    internal bool IsArgumentList(string argumentsSql, int argumentCount)
    {
        var tree = _parser.Parse(CreateSql("pgproj_defaults", argumentsSql));
        if (tree.HasErrors || string.IsNullOrWhiteSpace(tree.RawJsonAst))
        {
            return false;
        }

        using var document = PgQueryJson.Parse(tree.RawJsonAst);
        return document.RootElement.TryGetProperty("stmts", out var statements)
            && statements.ValueKind == JsonValueKind.Array
            && statements.GetArrayLength() == 1
            && statements[0].TryGetProperty("stmt", out var statement)
            && statement.TryGetProperty("CreateFunctionStmt", out var create)
            && (create.TryGetProperty("parameters", out var parameters) ? parameters.GetArrayLength() : 0) == argumentCount
            && create.TryGetProperty("options", out var options)
            && options.GetArrayLength() == 2;
    }

    /// <summary>Reads the server's answer: one default per argument, null where an argument has none.</summary>
    internal static IReadOnlyList<string?>? ReadDefaults(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Array
            ? [.. document.RootElement.EnumerateArray().Select(static value => value.ValueKind == JsonValueKind.Null ? null : value.GetString()?.Trim())]
            : null;
    }

    /// <summary>Puts each argument's rendering on its parameter, in order, and marks the signature rendered.</summary>
    internal static RoutineSignature WithRenderings(RoutineSignature signature, IReadOnlyList<string?> defaults)
    {
        var argument = 0;
        return signature with
        {
            Parameters = [.. signature.Parameters.Select(parameter => parameter.IsArgument ? parameter with { ServerRenderedDefault = defaults[argument++] } : parameter)],
            HasServerRenderedDefaults = true,
        };
    }

    private static bool IsCandidate(RoutineSignature? project, RoutineSignature? live)
        => project is not null
            && live is not null
            && HasDefault(project) | HasDefault(live)
            && project.Parameters.Count(static parameter => parameter.IsArgument) == live.Parameters.Count(static parameter => parameter.IsArgument);

    private static bool HasDefault(RoutineSignature signature)
        => signature.Parameters.Any(static parameter => parameter.IsArgument && !string.IsNullOrWhiteSpace(parameter.DefaultExpression));

    private async Task<(RoutineSignature Project, RoutineSignature Live)?> TryRenderBothAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        RoutineSignature project,
        RoutineSignature live,
        int position,
        string subject,
        CancellationToken cancellationToken)
    {
        if (await TryRenderAsync(connection, transaction, live, $"pgproj_defaults_live_{position}", subject, cancellationToken) is { } liveDefaults
            && await TryRenderAsync(connection, transaction, project, $"pgproj_defaults_{position}", subject, cancellationToken) is { } projectDefaults)
        {
            return (WithRenderings(project, projectDefaults), WithRenderings(live, liveDefaults));
        }

        return null;
    }

    private async Task<IReadOnlyList<string?>?> TryRenderAsync(
        NpgsqlConnection connection,
        NpgsqlTransaction transaction,
        RoutineSignature signature,
        string name,
        string subject,
        CancellationToken cancellationToken)
    {
        var argumentsSql = ArgumentsSql(signature);
        var argumentCount = signature.Parameters.Count(static parameter => parameter.IsArgument);
        if (!IsArgumentList(argumentsSql, argumentCount))
        {
            return null;
        }

        var defaults = ReadDefaults(await RolledBackRendering.TryRenderAsync(
            connection,
            transaction,
            name,
            [CreateSql($"pg_temp.{name}", argumentsSql)],
            $"SELECT pg_catalog.json_agg(pg_catalog.pg_get_function_arg_default(p.oid, n.n) ORDER BY n.n)::text FROM pg_catalog.pg_proc p "
                + $"CROSS JOIN LATERAL pg_catalog.generate_series(1, p.pronargs) AS n(n) WHERE p.oid = 'pg_temp.{name}'::regproc;",
            cancellationToken,
            LockWaits,
            subject));
        return defaults is not null && defaults.Count == argumentCount ? defaults : null;
    }

    private static string CreateSql(string name, string argumentsSql)
        => $"CREATE FUNCTION {name}({argumentsSql}) RETURNS void LANGUAGE sql AS 'SELECT NULL';";

    private static string Subject(string kind, string? schema, string name)
        => $"the parameter defaults of {kind} {SqlIdentifiers.Quote(schema ?? "public")}.{SqlIdentifiers.Quote(name)}";
}

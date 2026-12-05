using PgProj.Core;
using PgProj.Deploy;
using PgProj.Semantics;

namespace PgProj.Engine;

/// <summary>
/// The words of a publish's warnings and refusals, and the checks on its request (G-309c; these were in <c>PublishCommand</c>, <c>TenantPublish</c>, and
/// <c>TenantDiffOutput</c>). The texts are what <c>pgproj publish</c> has always printed.
/// </summary>
internal static class PublishTexts
{
    /// <summary>
    /// The warning for a printed or written <c>--concurrently</c> script (G-271): the script carries its transaction (G-165), but the statements below the
    /// marker cannot run in a transaction block, so they run after it commits, and a client that goes on after an error would run them after a failed one.
    /// </summary>
    public const string ConcurrentScriptWarning =
        "Warning: the statements below the line \"" + ConcurrentPublishPlan.Marker + "\" run outside the script's transaction, after its COMMIT, one at a time. "
        + "Run the script with psql -v ON_ERROR_STOP=1 -f <file>, so they are not run after a failed transaction; or use pgproj publish --execute --concurrently.";

    /// <summary>
    /// A printed or written script for tenants (G-290): each part carries a transaction of its own (G-165), as <c>--execute</c> runs them, so a part that
    /// fails leaves the parts before it committed, and a client that goes on after an error runs the parts after it.
    /// </summary>
    public const string TenantScriptWarning =
        "Warning: the shared part and each tenant's part (after its \"-- pgproj: tenant\" line) are transactions of their own, as pgproj publish --execute runs them: "
        + "a part that fails is rolled back and leaves the parts before it committed. Run the script with psql -v ON_ERROR_STOP=1 -f <file>, so it stops at the part that fails.";

    /// <summary>The variables pgproj sets for a tenant's scripts (G-290e); the environment may not give them (G-336).</summary>
    public static bool IsTenantVariable(string name) => name is "tenant_schema" or "tenant_id";

    /// <summary>
    /// What is wrong with a request's <see cref="PublishRequest.Variables"/> (G-336), or null: a name psql's variable syntax cannot spell (letters, digits,
    /// and <c>_</c>), or a tenant's variable, which pgproj sets.
    /// </summary>
    public static string? VariablesProblem(IReadOnlyDictionary<string, string> variables)
    {
        ArgumentNullException.ThrowIfNull(variables);

        var badNames = variables.Keys.Where(static name => name.Length == 0 || !name.All(static character => char.IsLetterOrDigit(character) || character == '_')).ToArray();
        if (badNames.Length > 0)
        {
            return $"a variable's name may hold only letters, digits, and _: {string.Join(", ", badNames.Select(static name => $"\"{name}\""))}.";
        }

        var tenantNames = variables.Keys.Where(IsTenantVariable).ToArray();
        return tenantNames.Length > 0
            ? $"{string.Join(" and ", tenantNames)} {(tenantNames.Length == 1 ? "is" : "are")} set by pgproj for each tenant and cannot be given as a variable ({string.Join(", ", tenantNames.Select(static name => VariablePrefix + name))})."
            : null;
    }

    /// <summary>The prefix of the environment variables the CLI reads a script's variables from (G-336): <c>PGPROJ_VAR_app_password</c> is <c>:'app_password'</c>.</summary>
    public const string VariablePrefix = "PGPROJ_VAR_";

    /// <summary>The variables the scripts of <paramref name="scripts"/> use, each once, in order (G-336); a tenant's values are already in them.</summary>
    public static IReadOnlyList<string> VariablesUsed(IEnumerable<string> scripts)
        => scripts.SelectMany(PgProj.Parser.ScriptVariables.Names).Distinct(StringComparer.Ordinal).ToArray();

    /// <summary>The note for a printed or written script that uses variables (G-336): it keeps them, and how to run it.</summary>
    public static string DescribeVariablesKept(IReadOnlyList<string> names)
        => $"Warning: the script uses {Names(names)}, which only pgproj publish --execute fills in (from {VariablePrefix}<name>); the script keeps them as written. "
            + $"Run it with psql {string.Join(" ", names.Select(static name => $"-v {name}=..."))} -f <file>.";

    /// <summary>The refusal of <c>--execute</c> when a variable the script uses has no value (G-336).</summary>
    public static string DescribeVariablesMissing(IReadOnlyList<string> missing)
        => $"Publish failed: the script uses {Names(missing)}, which {(missing.Count == 1 ? "has" : "have")} no value, so nothing was run. "
            + $"Set {string.Join(", ", missing.Select(static name => VariablePrefix + name))} in the environment.";

    /// <summary>
    /// The names <c>--apply-secrets</c> lists that no user mapping's options use (G-347), in the order given; none when it lists no names (every variable) or is
    /// not given. A name that matches nothing would send nothing, and the run used to report success.
    /// </summary>
    public static IReadOnlyList<string> UnknownSecrets(IReadOnlyList<string>? applySecrets, DatabaseModel model)
    {
        if (applySecrets is not { Count: > 0 })
        {
            return [];
        }

        var known = SecretVariables(model).ToHashSet(StringComparer.Ordinal);
        return [.. applySecrets.Where(name => !known.Contains(name)).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The variables the project's user mappings' options use, which <c>--apply-secrets</c> can send (G-347).</summary>
    public static IReadOnlyList<string> SecretVariables(DatabaseModel model)
        => [.. model.UserMappings.Values.SelectMany(static mapping => mapping.Options).Select(static option => option.Variable).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>What <c>publish</c> says of <c>--apply-secrets</c> names no user mapping uses (G-347): with <c>--execute</c> it refuses before anything runs.</summary>
    public static string DescribeUnknownSecrets(IReadOnlyList<string> unknown, IReadOnlyList<string> known, bool executing)
    {
        var lead = executing ? "Publish failed: " : "Warning: ";
        var outcome = executing ? "so nothing was run" : "and publish --execute refuses it";
        var usable = known.Count == 0 ? "The project's user mappings use no variable." : $"The project's user mappings use {Names(known)}.";
        return $"{lead}--apply-secrets names {Names(unknown)}, which no user mapping's options use, {outcome}. {usable}";
    }

    private static string Names(IReadOnlyList<string> names) => string.Join(", ", names.Select(static name => $":'{name}'"));

    /// <summary>
    /// A duration PostgreSQL's <c>lock_timeout</c> accepts (G-270, G-358): a number with an optional unit (<c>us</c>, <c>ms</c>, <c>s</c>, <c>min</c>, <c>h</c>,
    /// <c>d</c>, lowercase, since the server reads units case-sensitively), milliseconds without one. It is read the way the server reads it: a value with a
    /// unit is rounded to the next smaller unit and then to whole milliseconds, which must be at most 2147483647. A leading zero is refused (the server reads
    /// <c>010</c> as octal), and so is a value that is not zero but rounds to 0 milliseconds, which would turn the timeout off.
    /// </summary>
    public static bool IsDuration(string value)
    {
        var match = System.Text.RegularExpressions.Regex.Match(value.Trim(), @"^((?:0|[1-9][0-9]*)(?:\.[0-9]+)?)[ 	]*(us|ms|s|min|h|d)?$");
        if (!match.Success || !decimal.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var number))
        {
            return false;
        }

        // Milliseconds per unit, and per the next smaller one (guc.c's convert_to_base_unit rounds to it); rint is round-half-even.
        var (perUnit, perSmaller) = match.Groups[2].Value switch
        {
            "d" => (86_400_000m, 3_600_000m),
            "h" => (3_600_000m, 60_000m),
            "min" => (60_000m, 1_000m),
            "s" => (1_000m, 1m),
            "ms" => (1m, 0.001m),
            "us" => (0.001m, 0m),
            _ => (1m, 0m),
        };

        // Far past the limit in any unit; keeps the arithmetic below in range.
        if (number > 1_000_000_000_000m)
        {
            return false;
        }

        var milliseconds = number * perUnit;
        if (perSmaller != 0m)
        {
            milliseconds = Math.Round(milliseconds / perSmaller, MidpointRounding.ToEven) * perSmaller;
        }

        milliseconds = Math.Round(milliseconds, MidpointRounding.ToEven);
        return milliseconds <= int.MaxValue && (milliseconds > 0m || number == 0m);
    }

    /// <summary>What is wrong with a request's options taken together, or null: the words <c>pgproj publish</c> says them in (without its <c>Publish failed:</c> lead).</summary>
    public static string? RequestProblem(bool concurrently, bool commentsOnly, string? lockTimeout)
    {
        if (concurrently && commentsOnly)
        {
            return "--concurrently and --comments-only cannot be used together (a comments-only script builds nothing).";
        }

        return lockTimeout is not null && !IsDuration(lockTimeout) ? LockTimeoutProblem(lockTimeout) : null;
    }

    /// <summary>What is wrong with a <c>--lock-timeout</c> that is not a duration.</summary>
    public static string LockTimeoutProblem(string lockTimeout) => $"--lock-timeout takes a duration such as 5s, 500ms, or 2min (0 to wait as long as the server allows, otherwise at least 1ms and at most about 24 days), not '{lockTimeout}'.";

    /// <summary>Every relation name the database has outside the system schemas, which an index <c>--concurrently</c> builds on a partition must not take (G-271).</summary>
    public static async Task<IReadOnlySet<(string Schema, string Name)>> ReadRelationNamesAsync(Npgsql.NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        const string Sql = "select n.nspname, c.relname from pg_catalog.pg_class c inner join pg_catalog.pg_namespace n on n.oid = c.relnamespace where n.nspname not in ('pg_catalog', 'information_schema') and n.nspname not like 'pg_toast%'";
        var names = new HashSet<(string, string)>();
        await using var command = new Npgsql.NpgsqlCommand(Sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            names.Add((reader.GetString(0), reader.GetString(1)));
        }

        return names;
    }

    /// <summary>
    /// What the project uses that the server it is published to does not accept (G-121). <c>--execute</c> refuses to run the script, since the
    /// server would fail partway through; a script that is only shown or written (<c>--dry-run</c>, <c>--output</c>) may be meant for another
    /// server, so it only warns.
    /// </summary>
    public static string DescribeNewerThanServer(IReadOnlyList<ServerFeature> features, int serverMajorVersion, bool executing)
    {
        var lines = features.Take(10).Select(static feature => $"  {feature.Description} (needs PostgreSQL {feature.MinimumMajorVersion})").ToList();
        if (features.Count > 10)
        {
            lines.Add($"  ... and {features.Count - 10} more");
        }

        var header = executing
            ? $"the project uses features the server (PostgreSQL {serverMajorVersion}) does not have, so the script was not run:"
            : $"Warning: the project uses features the server (PostgreSQL {serverMajorVersion}) does not have, so this script cannot run on it:";
        return header + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// The tablespaces the project's tables name that the server does not have (G-151). pgproj never creates a tablespace (it is cluster-wide and
    /// needs a directory on the database server), so <c>--execute</c> refuses to run the script, which PostgreSQL would stop partway through;
    /// a script that is only shown or written may be meant for another server, so it only warns.
    /// </summary>
    public static string DescribeMissingTablespaces(IReadOnlyList<MissingTablespace> missing, bool executing)
    {
        var lines = missing.Take(10).Select(static item => $"  tablespace \"{item.TablespaceName}\", named by {string.Join(", ", item.Tables.Take(5))}{(item.Tables.Count > 5 ? $" and {item.Tables.Count - 5} more" : string.Empty)}").ToList();
        if (missing.Count > 10)
        {
            lines.Add($"  ... and {missing.Count - 10} more");
        }

        var header = executing
            ? "the project's tables name tablespaces the server does not have, so the script was not run:"
            : "Warning: the project's tables name tablespaces the server does not have, so this script cannot run on it:";
        var advice = executing
            ? "Create the tablespaces first (CREATE TABLESPACE needs a superuser and a directory on the database server; pgproj does not create them), or remove the TABLESPACE clause."
            : "pgproj does not create tablespaces: create them on the server first, or remove the TABLESPACE clause.";
        return header + Environment.NewLine + string.Join(Environment.NewLine, lines) + Environment.NewLine + advice;
    }

    /// <summary>
    /// The roles the project's grants name that the server does not have and the pre-deploy script does not create (G-147). A role is
    /// cluster-wide, so pgproj does not model or create one; <c>--execute</c> refuses to run the script, which PostgreSQL would stop partway
    /// through, and a script that is only shown or written may be meant for another server, so it only warns.
    /// </summary>
    public static string DescribeMissingRoles(IReadOnlyList<MissingRole> missing, bool executing)
    {
        var lines = missing.Take(10).Select(static item => $"  role \"{item.RoleName}\", named by {string.Join(", ", item.NamedBy.Take(5))}{(item.NamedBy.Count > 5 ? $" and {item.NamedBy.Count - 5} more" : string.Empty)}").ToList();
        if (missing.Count > 10)
        {
            lines.Add($"  ... and {missing.Count - 10} more");
        }

        var header = executing
            ? "the project's grants and owners name roles the server does not have, so the script was not run:"
            : "Warning: the project's grants and owners name roles the server does not have, so this script cannot run on it:";
        const string Advice = "pgproj does not create roles (they are cluster-wide): create them on the server first, or create them in the pre-deploy script.";
        return header + Environment.NewLine + string.Join(Environment.NewLine, lines) + Environment.NewLine + Advice;
    }

    /// <summary>The warning for schemas named as tenants' are that the query or file no longer lists (G-290, the user's wording of 2026-10-14).</summary>
    public static string DescribeFormerTenants(IReadOnlyList<string> schemas, bool forPublish)
        => $"{(schemas.Count == 1 ? $"{schemas[0]} is" : $"{string.Join(", ", schemas)} are")} no longer {(schemas.Count == 1 ? "a tenant" : "tenants")}: the tenant list does not include "
            + $"{(schemas.Count == 1 ? "it" : "them")}. pgproj {(forPublish ? "left" : "leaves")} {(schemas.Count == 1 ? "the schema" : "these schemas")} and everything in "
            + $"{(schemas.Count == 1 ? "it" : "them")} as they are, and never drops a tenant's schema. If {(schemas.Count == 1 ? "it is" : "they are")} no longer needed, drop "
            + $"{(schemas.Count == 1 ? "it" : "them")} by other means (for example DROP SCHEMA {schemas[0]} CASCADE).";
}

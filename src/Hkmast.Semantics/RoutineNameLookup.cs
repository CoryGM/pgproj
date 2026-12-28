using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Finds the routine a statement names without an argument list (<c>ON FUNCTION app.f</c>, <c>COMMENT ON PROCEDURE app.p</c>), as PostgreSQL's
/// <c>LookupFuncWithArgs</c> does (G-426, G-427): the candidates are first narrowed by the kind the statement names (<c>FUNCTION</c>: functions and aggregates;
/// <c>PROCEDURE</c>: procedures), then exactly one must remain. So a function and a procedure of one name are not ambiguous: <c>ON FUNCTION h</c> is the function,
/// <c>ON PROCEDURE h</c> the procedure. Without a schema either, the candidates are those of every schema on the search path, but for one whose argument types a routine in an earlier
/// schema has too, which that one hides (G-503). None is PostgreSQL's "could not find a function named", two or more its "function name ... is not unique".
/// </summary>
internal static class RoutineNameLookup
{
    /// <summary>A routine found: <see cref="Kind"/> is <c>function</c>, <c>aggregate</c>, or <c>procedure</c>; <see cref="ArgumentTypes"/> are as its grants key them.</summary>
    public sealed record Match(string Kind, ISemanticNode Node, IReadOnlyList<string> ArgumentTypes);

    /// <summary>The outcome: <see cref="Found"/>, or the reason there is none (<see cref="Problem"/>, PostgreSQL's words) and whether the project has the name at all.</summary>
    public sealed record Result(Match? Found, string? Problem, bool NameIsDeclared);

    /// <summary>
    /// The routine of kind <paramref name="statementKind"/> (<c>function</c> or <c>procedure</c>) named <paramref name="name"/> in <paramref name="schemaName"/>
    /// (any schema when null), written without an argument list. <paramref name="searchPath"/> is given when the statement did not write the schema: the routine is then
    /// looked for in each of its schemas.
    /// </summary>
    public static Result FindWithoutArguments(DatabaseModel model, string statementKind, string? schemaName, string name, IReadOnlyList<string>? searchPath = null)
    {
        ArgumentNullException.ThrowIfNull(model);

        var all = (searchPath is null ? Named(model, schemaName, name) : Visible(model, name, searchPath)).ToArray();
        var ofKind = all.Where(match => Accepts(statementKind, match.Kind)).ToArray();
        var written = Written(schemaName, name, searchPath);
        return ofKind.Length switch
        {
            1 => new Result(ofKind[0], null, true),
            0 => new Result(null, $"could not find a {statementKind} named \"{written}\"", all.Length > 0),
            _ => new Result(null, $"{statementKind} name \"{written}\" is not unique{(searchPath is null ? string.Empty : $" ({string.Join(", ", ofKind.Select(static match => match.Node.Key))})")}", true),
        };
    }

    /// <summary>The routine's name as the statement wrote it: without a schema when it is looked for along <paramref name="searchPath"/>.</summary>
    public static string Written(string? schemaName, string name, IReadOnlyList<string>? searchPath)
        => searchPath is not null || string.IsNullOrWhiteSpace(schemaName) ? name : $"{schemaName}.{name}";

    /// <summary>
    /// The path a routine written without a schema is looked for along, or null for one written with it. <paramref name="schemaName"/> is the schema the name was given, which
    /// may have a path of its own (a tenant template's, G-290); an element of <c>CREATE SCHEMA s</c> has <c>s</c> first (G-415).
    /// </summary>
    public static IReadOnlyList<string>? PathFor(DatabaseModel model, SqlNode statement, string? schemaName, bool isSchemaDefaulted)
        => !isSchemaDefaulted ? null
            : statement.SchemaElementOf is not null ? model.SearchPathFor(statement)
            : model.SearchPathFor(schemaName);

    /// <summary>The routines of a name along the path, without those a routine of the same argument types in an earlier schema hides, whatever their kinds.</summary>
    private static IEnumerable<Match> Visible(DatabaseModel model, string name, IReadOnlyList<string> searchPath)
    {
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        return searchPath
            .Distinct(StringComparer.Ordinal)
            .SelectMany(schema => Named(model, schema, name))
            .Where(match => signatures.Add(DatabaseModel.CanonicalArgumentTypeSignature(string.Join(", ", match.ArgumentTypes))));
    }

    /// <summary>
    /// Whether a statement naming a <paramref name="statementKind"/> may name a routine of <paramref name="kind"/>: an aggregate is a function to it, only an
    /// aggregate is one to <c>AGGREGATE</c> (G-428), and every kind is one to <c>ROUTINE</c> (G-429).
    /// </summary>
    public static bool Accepts(string statementKind, string kind)
        => statementKind switch
        {
            "procedure" => kind == "procedure",
            "aggregate" => kind == "aggregate",
            "routine" => true,
            _ => kind is "function" or "aggregate",
        };

    /// <summary>The project's routines of every kind named as given, in key order, so a result never depends on the order the files were read in.</summary>
    public static IEnumerable<Match> Named(DatabaseModel model, string? schemaName, string name)
    {
        bool Is(string? candidateSchema, string candidateName)
            => string.Equals(candidateName, name, StringComparison.Ordinal)
                && (schemaName is null || string.Equals(candidateSchema, schemaName, StringComparison.Ordinal));

        foreach (var function in model.Functions.Values.Where(function => Is(function.SchemaName, function.Name)).OrderBy(static function => function.Key, StringComparer.Ordinal))
        {
            yield return new Match("function", function, Arguments(function.Signature));
        }

        // An aggregate is named as a function (G-369): its argument types, without VARIADIC.
        foreach (var aggregate in model.Aggregates.Values.Where(aggregate => Is(aggregate.SchemaName, aggregate.Name)).OrderBy(static aggregate => aggregate.Key, StringComparer.Ordinal))
        {
            yield return new Match("aggregate", aggregate, aggregate.Arguments
                .Select(static argument => argument.StartsWith("VARIADIC ", StringComparison.OrdinalIgnoreCase) ? argument["VARIADIC ".Length..].Trim() : argument)
                .ToArray());
        }

        foreach (var procedure in model.Procedures.Values.Where(procedure => Is(procedure.SchemaName, procedure.Name)).OrderBy(static procedure => procedure.Key, StringComparer.Ordinal))
        {
            yield return new Match("procedure", procedure, Arguments(procedure.Signature));
        }
    }

    // Stryker disable once conditional,string : the pipeline gives every function and procedure a signature (ExtractRoutineSignature never returns null) and every parameter a type, so neither fallback is used
    private static IReadOnlyList<string> Arguments(RoutineSignature? signature)
        => signature is null
            ? []
            : signature.Parameters.Where(static parameter => parameter.IsArgument).Select(static parameter => parameter.DataType ?? string.Empty).ToArray();
}

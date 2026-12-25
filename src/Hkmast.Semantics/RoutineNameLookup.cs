using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Finds the routine a statement names without an argument list (<c>ON FUNCTION app.f</c>, <c>COMMENT ON PROCEDURE app.p</c>), as PostgreSQL's
/// <c>LookupFuncWithArgs</c> does (G-426, G-427): the candidates are first narrowed by the kind the statement names (<c>FUNCTION</c>: functions and aggregates;
/// <c>PROCEDURE</c>: procedures), then exactly one must remain. So a function and a procedure of one name are not ambiguous: <c>ON FUNCTION h</c> is the function,
/// <c>ON PROCEDURE h</c> the procedure. None is PostgreSQL's "could not find a function named", two or more its "function name ... is not unique".
/// </summary>
internal static class RoutineNameLookup
{
    /// <summary>A routine found: <see cref="Kind"/> is <c>function</c>, <c>aggregate</c>, or <c>procedure</c>; <see cref="ArgumentTypes"/> are as its grants key them.</summary>
    public sealed record Match(string Kind, ISemanticNode Node, IReadOnlyList<string> ArgumentTypes);

    /// <summary>The outcome: <see cref="Found"/>, or the reason there is none (<see cref="Problem"/>, PostgreSQL's words) and whether the project has the name at all.</summary>
    public sealed record Result(Match? Found, string? Problem, bool NameIsDeclared);

    /// <summary>
    /// The routine of kind <paramref name="statementKind"/> (<c>function</c> or <c>procedure</c>) named <paramref name="name"/> in <paramref name="schemaName"/>
    /// (any schema when null), written without an argument list.
    /// </summary>
    public static Result FindWithoutArguments(DatabaseModel model, string statementKind, string? schemaName, string name)
    {
        ArgumentNullException.ThrowIfNull(model);

        var all = Named(model, schemaName, name).ToArray();
        var ofKind = all.Where(match => Accepts(statementKind, match.Kind)).Take(2).ToArray();
        var written = string.IsNullOrWhiteSpace(schemaName) ? name : $"{schemaName}.{name}";
        return ofKind.Length switch
        {
            1 => new Result(ofKind[0], null, true),
            0 => new Result(null, $"could not find a {statementKind} named \"{written}\"", all.Length > 0),
            _ => new Result(null, $"{statementKind} name \"{written}\" is not unique", true),
        };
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

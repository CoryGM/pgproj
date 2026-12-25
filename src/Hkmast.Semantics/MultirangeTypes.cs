namespace Hkmast.Semantics;

/// <summary>
/// A multirange type is created with its range type and is no type of the model's own (G-204): a column, routine, or other type that names one
/// uses the range that makes it. The multirange is in the range's schema unless its <c>MULTIRANGE_TYPE_NAME</c> names another, and has
/// PostgreSQL's default name (<see cref="RangeTypeOptionsDefinition.DefaultMultirangeName"/>) unless that option gives one.
/// </summary>
public static class MultirangeTypes
{
    /// <summary>
    /// The project's range type whose multirange <paramref name="reference"/> names, looked for in <paramref name="schemaName"/> (or
    /// <c>public</c>) when the reference has no schema; null when it names none.
    /// </summary>
    public static TypeDefinition? FindRange(DatabaseModel model, string? schemaName, string? reference)
    {
        ArgumentNullException.ThrowIfNull(model);

        // A reference is the model's unquoted dotted form (s.many spans): split on the dot alone, since the identifier parser drops spaces.
        // Stryker disable once String : a null reference finds nothing either way: as empty it is refused just below, and as any other placeholder it names no multirange
        var referenceParts = (reference ?? string.Empty).Split('.', StringSplitOptions.TrimEntries);
        // Stryker disable once Block : an empty name matches no range below either
        if (referenceParts[^1].Length == 0)
        {
            return null;
        }

        // Stryker disable once String : an unqualified reference also matches a range whose multirange is in public, so an empty default schema finds the same ranges
        var referenceSchema = referenceParts.Length > 1 ? referenceParts[^2] : schemaName ?? "public";
        foreach (var type in model.Types.Values)
        {
            var range = type.RangeOptions;
            if (range is null)
            {
                continue;
            }

            var parts = Hkmast.Parser.SqlIdentifiers.SplitQualifiedName(range.MultirangeTypeName);
            // Stryker disable once String : a range type read from SQL always has its name
            var name = parts.Count > 0 ? parts[^1] : RangeTypeOptionsDefinition.DefaultMultirangeName(type.Name ?? string.Empty);
            // Stryker disable once String : a range type read from SQL always has its schema (the parser qualifies it), so the fallback is never taken
            var schema = parts.Count > 1 ? parts[^2] : type.SchemaName ?? "public";
            if (Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(referenceParts[^1], name)
                && (Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(referenceSchema, schema)
                    || (referenceParts.Length == 1 && Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(schema, "public"))))
            {
                return type;
            }
        }

        return null;
    }
}

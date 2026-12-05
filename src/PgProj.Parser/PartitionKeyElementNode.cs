namespace PgProj.Parser;

/// <summary>
/// One element of a <c>PARTITION BY RANGE/LIST/HASH (...)</c> key, in the order written (G-24c). Exactly one of
/// <see cref="Name"/> (a plain column) or <see cref="RawExpression"/> (anything else, sliced verbatim rather than re-rendered,
/// the same reasoning as <c>ConstraintIndexTextReader</c>, G-73) is set.
/// </summary>
public sealed record PartitionKeyElementNode(string? Name, string? RawExpression)
{
    /// <summary>The key column's <c>COLLATE</c>, its name parts joined with dots, or null when it states none (G-240). An expression's is part of its <see cref="RawExpression"/>.</summary>
    public string? CollationName { get; init; }

    /// <summary>The key column's operator class (<c>text_pattern_ops</c>), its name parts joined with dots, or null (G-240). An expression's is part of its <see cref="RawExpression"/>.</summary>
    public string? OperatorClassName { get; init; }

    private readonly PlaceSlot<string> _expressionAst = PlaceSlot<string>.Empty;

    /// <summary>
    /// pg_query's tree for <see cref="RawExpression"/>, so what the expression names (a function, a cast's type, an operator, a collation) can be read from it
    /// (G-371): PostgreSQL resolves a partition key when the table is created. Null for a plain column. Never part of the element's equality (the key is
    /// compared by its text), and not in <c>--dump-model</c>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? ExpressionAst
    {
        get => _expressionAst.Value;
        init => _expressionAst = new PlaceSlot<string>(value);
    }

    /// <summary>An expression key's parse tree (pg_query's <c>PartitionElem</c>: the expression, its <c>COLLATE</c>, and its operator class), for its comparison form (G-365); null for a column key.</summary>
    public string? ElementAst { get; init; }

    /// <summary>
    /// The expression's comparison form (G-365), from <see cref="ElementAst"/> through <see cref="TriggerWhenConditionCanonicalizer"/>, set by the
    /// normalization pass; null for a column key or when there is no tree. The written <see cref="RawExpression"/> stays what is deployed.
    /// </summary>
    public string? NormalizedExpression { get; init; }

    /// <summary>
    /// The element as SQL: the column (quoted when its spelling needs it, <c>"Code"</c>, G-396) or expression, then <c>COLLATE</c> and the operator class when it states them (G-240).
    /// <paramref name="quoteName"/> quotes a collation or operator class name.
    /// </summary>
    public string ToSql(Func<string, string>? quoteName = null)
    {
        quoteName ??= static name => name;
        var text = Name is null ? RawExpression ?? string.Empty : SqlIdentifiers.QuoteName(Name);
        if (!string.IsNullOrWhiteSpace(CollationName))
        {
            text += " COLLATE " + quoteName(CollationName);
        }

        if (!string.IsNullOrWhiteSpace(OperatorClassName))
        {
            text += " " + quoteName(OperatorClassName);
        }

        return text;
    }
}

namespace PgProj.Deploy;

/// <summary>
/// Where one field of a composite value rebuilt by name comes from (G-119, G-395): the old field of the same name, or none (the field is NULL). A field whose
/// old and new types are two different composite types is rebuilt by name in turn (<see cref="Nested"/>), read as <see cref="NestedType"/>.
/// </summary>
public sealed record CompositeFieldSource(string TargetName, string? SourceName)
{
    /// <summary>For a field that moves between two different composite types: how its own fields are rebuilt; null when the field is read as it is.</summary>
    public CompositeRow? Nested { get; init; }

    /// <summary>The type <see cref="Nested"/> builds the field as (the new field's composite type, or the domain over it), quoted and qualified.</summary>
    public string? NestedType { get; init; }
}

/// <summary>
/// A composite value of one type rebuilt as another by field name (the user's decisions for G-119 and G-395): each of the new type's fields taken from the old
/// field of its name, NULL when the old type has none, and the whole read back through text, so each field is parsed by its new type and a value that does not
/// fit fails loudly instead of being cut. A null value stays null; a value whose fields are all null stays one (<c>v::text IS NULL</c> tells them apart, which
/// <c>v IS NULL</c> does not).
/// </summary>
public sealed record CompositeRow(IReadOnlyList<string> SourceFieldNames, IReadOnlyList<CompositeFieldSource> Fields)
{
    /// <summary>
    /// True when a value's text reads the same in both types: the same fields in the same order, none of them rebuilt in turn. An array then moves through its
    /// text (<c>c::text::new[]</c>).
    /// </summary>
    public bool LinesUp
        => Fields.All(static source => source.Nested is null)
            && SourceFieldNames.SequenceEqual(
                // Stryker disable once string : a field with no source maps to a name no field has either way, and the test after this one rejects it as well
                Fields.Select(static source => source.SourceName ?? string.Empty),
                StringComparer.Ordinal)
            &&
            // Stryker disable once linq : a field with no source has already failed the sequence test before this one, since no field has the empty name
            Fields.All(static source => source.SourceName is not null);

    /// <summary>A plan for two types that only share field names, nothing nested: what the composite swap did before G-395 for every field.</summary>
    public static CompositeRow ByName(IReadOnlyList<string> oldFieldNames, IReadOnlyList<string> newFieldNames)
        => new(oldFieldNames, [.. newFieldNames.Select(field => new CompositeFieldSource(field, oldFieldNames.Contains(field, StringComparer.Ordinal) ? field : null))]);

    /// <summary>The value in <paramref name="value"/>, of the old type, as <paramref name="targetType"/>.</summary>
    public string Expression(string value, string targetType)
    {
        var fields = Fields.Select(field => field switch
        {
            { SourceName: null } => "NULL",
            { Nested: { } nested, NestedType: { } nestedType } => nested.Expression($"({value}).{EnumSwapSql.Quote(field.SourceName)}", nestedType),
            _ => $"({value}).{EnumSwapSql.Quote(field.SourceName)}",
        });
        return $"CASE WHEN {value}::text IS NULL THEN NULL ELSE ROW({string.Join(", ", fields)})::text::{targetType} END";
    }

    /// <summary>
    /// The function an array column whose fields do not line up moves through (an <c>ALTER ... USING</c> takes no subquery): each element rebuilt, in order,
    /// with its nulls; an empty array stays empty, a null one null, and a multi-dimensional one is refused by name.
    /// </summary>
    /// <param name="function">The function's quoted, qualified name.</param>
    /// <param name="oldArrayType">The column's type before the move, an array.</param>
    /// <param name="newArrayType">The column's type after the move.</param>
    /// <param name="elementType">The type each element is rebuilt as.</param>
    /// <param name="typeText">The new type's name, as the refusal says it.</param>
    /// <param name="changed">True for a composite type rebuilt under its columns (G-119), false for a column moved to another type (G-395): the refusal's words.</param>
    public string MoveFunction(string function, string oldArrayType, string newArrayType, string elementType, string typeText, bool changed)
        => $"CREATE FUNCTION {function}(v {oldArrayType}, c text) RETURNS {newArrayType} LANGUAGE plpgsql AS $pgproj_move$" + Environment.NewLine
            + "BEGIN" + Environment.NewLine
            + "    IF v IS NULL THEN RETURN NULL; END IF;" + Environment.NewLine
            + "    IF array_ndims(v) IS NULL THEN RETURN '{}'; END IF;" + Environment.NewLine
            + "    IF array_ndims(v) > 1 THEN" + Environment.NewLine
            + $"        RAISE EXCEPTION 'the column % holds a multi-dimensional array, which pgproj does not move to the {(changed ? "changed " : string.Empty)}composite type %', c, {typeText}" + Environment.NewLine
            + "            USING ERRCODE = 'feature_not_supported', HINT = 'Change the column by hand (ALTER TABLE ... ALTER COLUMN ... TYPE ... USING ...), or keep the type.';" + Environment.NewLine
            + "    END IF;" + Environment.NewLine
            + $"    RETURN ARRAY(SELECT {Expression("v[i]", elementType)} FROM generate_subscripts(v, 1) AS i ORDER BY i);" + Environment.NewLine
            + "END" + Environment.NewLine
            + "$pgproj_move$;";
}

/// <summary>
/// A column moved from one composite type to another (G-395, the user's decision of 2026-12-04): PostgreSQL has no cast between two composite types, so the
/// value is rebuilt by field name (<see cref="CompositeRow"/>), as a composite type's rebuild does (G-119). An array column moves through its text when its fields
/// line up, and otherwise through a function made for the move, created before the column's change and dropped after it. A move pgproj cannot make safely
/// (an array of composites inside the value whose fields do not line up) carries <see cref="Problem"/>, and the table's alter refuses it.
/// </summary>
public sealed record CompositeColumnMove
{
    /// <summary>For an operation that has no columns to move.</summary>
    public static IReadOnlyDictionary<string, CompositeColumnMove> Empty { get; } = new Dictionary<string, CompositeColumnMove>(PgProj.Parser.SqlIdentifiers.NameComparer);

    /// <summary>How each element (or the value) is rebuilt.</summary>
    public required CompositeRow Row { get; init; }

    /// <summary>True when the column is an array (or a domain over one) on both sides.</summary>
    public required bool IsArray { get; init; }

    /// <summary>The old composite type's name, as a message says it (<c>public.c1</c>).</summary>
    public required string OldTypeName { get; init; }

    /// <summary>The new composite type's name, as a message says it.</summary>
    public required string NewTypeName { get; init; }

    /// <summary>The column's type before the move, as the database's model writes it: the function's argument.</summary>
    public required string OldColumnType { get; init; }

    /// <summary>The type each element of an array is rebuilt as: the new column's element type, or the composite type under a domain over an array.</summary>
    public required string ElementType { get; init; }

    /// <summary>The function an array that does not line up moves through, quoted and qualified (<see cref="CompositeSwapOperation.MoveFunctionName"/>).</summary>
    public required string Function { get; init; }

    /// <summary>Why pgproj cannot make this move, for the table's alter to refuse it with; null when it can.</summary>
    public string? Problem { get; init; }

    private bool NeedsFunction => IsArray && !Row.LinesUp;

    /// <summary>What runs before the column's change: the function an array moves through, when it needs one.</summary>
    public IReadOnlyList<string> Before(string newColumnType)
        => NeedsFunction ? [Row.MoveFunction(Function, OldColumnType, newColumnType, ElementType, EnumSwapSql.Literal(NewTypeName), changed: false)] : [];

    /// <summary>The <c>USING</c> expression that moves the column <paramref name="quotedColumn"/> (of the table <paramref name="columnLabel"/> names) to <paramref name="newColumnType"/>.</summary>
    public string Using(string quotedColumn, string columnLabel, string newColumnType)
        => (IsArray, Row.LinesUp) switch
        {
            (false, _) => Row.Expression(quotedColumn, newColumnType),
            (true, true) => $"{quotedColumn}::text::{newColumnType}",
            (true, false) => $"{Function}({quotedColumn}, {EnumSwapSql.Literal(columnLabel)})",
        };

    /// <summary>What runs after the column's change: the function's drop, when it needed one.</summary>
    public IReadOnlyList<string> After() => NeedsFunction ? [$"DROP FUNCTION {Function}({OldColumnType}, text);"] : [];
}

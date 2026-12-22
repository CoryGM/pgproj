namespace Hkmast.Semantics;

public sealed record CompositeTypeFieldDefinition(
    string Name,
    string? DataType,
    string? RawType)
{
    /// <summary>
    /// The field's type in the canonical form a column's type is compared in
    /// (<see cref="ColumnTypeNormalizer.BuildComparableTypeSignature"/>), built from pg_query's parse of the field (G-99), so
    /// <c>varchar(10)</c> and PostgreSQL's <c>character varying(10)</c> are the same type. Null when the parse was not available;
    /// <see cref="DataType"/> is compared then. <see cref="RawType"/> stays what is deployed.
    /// </summary>
    public string? ComparableType { get; init; }

    /// <summary>
    /// How many array dimensions the field's type has, from pg_query's parse of it (<c>c1[]</c> is 1; a type named <c>"p[1]"</c> is 0) (G-461); null when the
    /// parse was not available. A type's name can end in brackets, so its text cannot say this. Not part of <c>--dump-model</c>: <see cref="ComparableType"/>
    /// carries it for comparison.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? ArrayDimensions { get; init; }

    /// <summary>
    /// The field's <c>COLLATE</c> as written (<c>C</c>, <c>app.ci</c>), or null when it states none (G-192). Deployed after the type and compared as
    /// <see cref="CollationNames"/> compares a column's collation.
    /// </summary>
    public string? CollationName { get; init; }

    /// <summary>
    /// <see cref="CollationName"/> resolved in its model (G-355), as <see cref="CollationNames.Resolved"/> gives it: what the diff and deploy compare. Null before
    /// normalization, and for a field with no collation.
    /// </summary>
    public string? ComparedCollationName { get; init; }

    private readonly Hkmast.Parser.PlaceSlot<SemanticLocation> _location = Hkmast.Parser.PlaceSlot<SemanticLocation>.Empty;

    /// <summary>
    /// Where the definition was written: its file and range (G-309e), for the diagnostics about it; null for one read from a database. Never part of the
    /// definition's equality, never compared, and not in <c>--dump-model</c>.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public SemanticLocation? Location
    {
        get => _location.Value;
        init => _location = new Hkmast.Parser.PlaceSlot<SemanticLocation>(value);
    }
}

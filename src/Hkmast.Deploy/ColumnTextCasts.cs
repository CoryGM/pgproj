using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Semantics;

namespace Hkmast.Deploy;

/// <summary>
/// The column moves PostgreSQL has no cast for, which go through text instead (G-389): from one enum type to another, and from one range type to another
/// (multirange to multirange the same), each written as the type itself or as a domain over it. <c>USING c::new</c> fails there with <c>42846</c>;
/// <c>USING c::text::new</c> (<c>c::text[]::new[]</c> for an array) reads each value back by its new type, and a value the new type cannot take (a label it lacks,
/// a bound that does not parse) stops the publish. A move between a type and a domain over it, or to or from a string type, has a cast and keeps it. A composite
/// type is not bridged: through text its fields would be matched by position, not by name, so a move between two composite types is rebuilt by field name
/// instead (<see cref="CompositeMove"/>, G-395).
/// </summary>
internal sealed class ColumnTextCasts
{
    private const string Composite = "composite";

    private static readonly HashSet<string> BuiltInRanges = new(StringComparer.Ordinal) { "int4range", "int8range", "numrange", "tsrange", "tstzrange", "daterange" };

    private static readonly HashSet<string> BuiltInMultiranges =
        new(StringComparer.Ordinal) { "int4multirange", "int8multirange", "nummultirange", "tsmultirange", "tstzmultirange", "datemultirange" };

    private readonly IReadOnlyDictionary<string, TypeDefinition> _oldTypes;
    private readonly IReadOnlyDictionary<string, TypeDefinition> _newTypes;

    private ColumnTextCasts(IReadOnlyDictionary<string, TypeDefinition> oldTypes, IReadOnlyDictionary<string, TypeDefinition> newTypes)
    {
        _oldTypes = oldTypes;
        _newTypes = newTypes;
    }

    /// <summary>For an operation that has no columns to move.</summary>
    public static IReadOnlyDictionary<string, string> Empty { get; } = new Dictionary<string, string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

    /// <summary>
    /// The types each side has, by key: the database's (a type the publish changes as it was, one it drops, one it keeps) and the project's (one it changes as it
    /// will be, one it adds, one it keeps). The graph holds the project's version of a type both sides have.
    /// </summary>
    public static ColumnTextCasts From(ChangeSet changes, DependencyGraph graph)
    {
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(changes);
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(graph);

        var oldTypes = new Dictionary<string, TypeDefinition>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var newTypes = new Dictionary<string, TypeDefinition>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var node in graph.Nodes.Values)
        {
            if (node.SemanticNode is TypeDefinition type)
            {
                oldTypes[type.Key] = type;
                if (graph.IsTargetNode(type.Key))
                {
                    newTypes[type.Key] = type;
                }
            }
        }

        foreach (var change in changes.Modified)
        {
            if (change.OldNode is TypeDefinition oldType)
            {
                oldTypes[oldType.Key] = oldType;
            }

            // Stryker disable once block : every graph Generate is given holds the project's objects as its targets (DependencyAnalyzer's of both models, or of the project alone), so the loop above has put the project's version in already
            if (change.NewNode is TypeDefinition newType)
            {
                newTypes[newType.Key] = newType;
            }
        }

        foreach (var change in changes.Removed)
        {
            if (change.Node is TypeDefinition removed)
            {
                oldTypes[removed.Key] = removed;
            }
        }

        // Stryker disable once block : every graph Generate is given holds the project's objects as its targets (DependencyAnalyzer's of both models, or of the project alone), so the loop over the graph has put an added type in already
        foreach (var change in changes.Added)
        {
            if (change.Node is TypeDefinition added)
            {
                newTypes[added.Key] = added;
            }
        }

        return new ColumnTextCasts(oldTypes, newTypes);
    }

    /// <summary>The columns of the table whose retype goes through text, each with the type it goes through (<c>text</c>, or <c>text[]</c> for an array).</summary>
    public IReadOnlyDictionary<string, string> Of(TableDefinition oldTable, TableDefinition newTable)
    {
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(oldTable);
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(newTable);

        var oldColumns = oldTable.Columns.ToDictionary(static column => column.Name, Hkmast.Parser.SqlIdentifiers.NameComparer);
        Dictionary<string, string>? casts = null;
        foreach (var newColumn in newTable.Columns)
        {
            var oldName = string.IsNullOrWhiteSpace(newColumn.RenamedFrom) || oldColumns.ContainsKey(newColumn.Name) ? newColumn.Name : newColumn.RenamedFrom!;
            if (oldColumns.TryGetValue(oldName, out var oldColumn) && For(oldColumn, newColumn) is { } cast)
            {
                (casts ??= new Dictionary<string, string>(Hkmast.Parser.SqlIdentifiers.NameComparer))[newColumn.Name] = cast;
            }
        }

        return casts ?? Empty;
    }

    /// <summary>
    /// The type a column moving from <paramref name="oldColumn"/>'s type to <paramref name="newColumn"/>'s goes through (<c>text</c>, or <c>text[]</c> when the
    /// database's is an array), or null when the move has a cast of its own.
    /// </summary>
    public string? For(ColumnDefinition oldColumn, ColumnDefinition newColumn)
    {
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(oldColumn);
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(newColumn);

        var (oldKind, oldType, oldIsArray, _) = Underlying(oldColumn.DataType, oldColumn.ArrayDimensions > 0, oldColumn.ReferencedTypes, _oldTypes);
        // Stryker disable once equality : the project's side is read only for its kind and type, not whether it is an array
        var (newKind, newType, _, _) = Underlying(newColumn.DataType, newColumn.ArrayDimensions > 0, newColumn.ReferencedTypes, _newTypes);
        // A composite type is not bridged through text, where its fields would be matched by position: it is rebuilt by name (CompositeMove, G-395).
        // Stryker disable once logical : a null kind always comes with a null type, so the comparison of the types below rejects it either way
        return oldKind is not null && oldKind != Composite && oldKind == newKind && !string.Equals(oldType, newType, StringComparison.Ordinal)
            ? oldIsArray ? "text[]" : "text"
            : null;
    }

    /// <summary>The columns of the table that move from one composite type to another (G-395), each with how its value is rebuilt.</summary>
    public IReadOnlyDictionary<string, CompositeColumnMove> CompositeMovesOf(TableDefinition oldTable, TableDefinition newTable)
    {
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(oldTable);
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(newTable);

        var oldColumns = oldTable.Columns.ToDictionary(static column => column.Name, Hkmast.Parser.SqlIdentifiers.NameComparer);
        Dictionary<string, CompositeColumnMove>? moves = null;
        foreach (var newColumn in newTable.Columns)
        {
            var oldName = string.IsNullOrWhiteSpace(newColumn.RenamedFrom) || oldColumns.ContainsKey(newColumn.Name) ? newColumn.Name : newColumn.RenamedFrom!;
            if (oldColumns.TryGetValue(oldName, out var oldColumn) && CompositeMove(oldColumn, newColumn) is { } move)
            {
                (moves ??= new Dictionary<string, CompositeColumnMove>(Hkmast.Parser.SqlIdentifiers.NameComparer))[newColumn.Name] = move;
            }
        }

        return moves ?? CompositeColumnMove.Empty;
    }

    /// <summary>
    /// How a column moving from one composite type to another (either written as a domain over it, alone or as an array) is rebuilt by field name (G-395), or
    /// null when the move is not between two different composite types (it has a cast, or goes through <see cref="For"/>). <paramref name="oldColumnType"/> is the
    /// column's type as the move's function takes it, when not as the database's model writes it (a composite type's rebuild renames the old type, G-119).
    /// </summary>
    public CompositeColumnMove? CompositeMove(ColumnDefinition oldColumn, ColumnDefinition newColumn, string? oldColumnType = null)
    {
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(oldColumn);
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(newColumn);

        var (oldKind, oldKey, oldIsArray, oldComposite) = Underlying(oldColumn.DataType, oldColumn.ArrayDimensions > 0, oldColumn.ReferencedTypes, _oldTypes);
        var (newKind, newKey, newIsArray, newComposite) = Underlying(newColumn.DataType, newColumn.ArrayDimensions > 0, newColumn.ReferencedTypes, _newTypes);
        // Stryker disable once logical : joining the two kind tests with && changes nothing: a kind that is not composite comes with no composite type, which the null tests after them catch
        if (oldKind != Composite || newKind != Composite || oldIsArray != newIsArray || oldComposite is null || newComposite is null
            || string.Equals(oldKey, newKey, StringComparison.Ordinal))
        {
            return null;
        }

        var problems = new List<string>();
        var row = Row(oldComposite, newComposite, 0, problems);
        var newColumnType = CreateOperation.BuildColumnTypeSql(newColumn);
        return new CompositeColumnMove
        {
            Row = row,
            IsArray = oldIsArray,
            OldTypeName = DisplayName(oldComposite),
            NewTypeName = DisplayName(newComposite),
            OldColumnType = oldColumnType ?? CreateOperation.BuildColumnTypeSql(oldColumn),
            ElementType = newColumn.ArrayDimensions > 0 ? StripArray(newColumnType, newColumn.ArrayDimensions) : EnumSwapSql.Qualify(newComposite.SchemaName, newComposite.Name),
            Function = EnumSwapSql.Qualify(newComposite.SchemaName, CompositeSwapOperation.MoveFunctionName(newComposite.Name)),
            Problem = problems.Count == 0 ? null : string.Join("; ", problems),
        };
    }

    /// <summary>
    /// How a value of the composite type <paramref name="oldType"/> is rebuilt as <paramref name="newType"/>: each of the new type's fields from the old field of
    /// its name, or NULL. A field whose old and new types are two different composite types (or domains over them) is rebuilt by name in turn; one that is an
    /// array of two composite types whose fields do not line up cannot be (a subquery would be needed), and is added to <paramref name="problems"/>.
    /// </summary>
    public CompositeRow Row(TypeDefinition oldType, TypeDefinition newType, int depth, List<string> problems)
    {
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(oldType);
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(newType);
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(problems);

        var oldFields = oldType.CompositeFields.ToDictionary(static field => field.Name, StringComparer.Ordinal);
        var fields = new List<CompositeFieldSource>();
        foreach (var newField in newType.CompositeFields)
        {
            if (!oldFields.TryGetValue(newField.Name, out var oldField))
            {
                fields.Add(new CompositeFieldSource(newField.Name, null));
                continue;
            }

            var (oldKind, oldKey, oldIsArray, oldNested) = Underlying(FieldTypeName(oldField), IsArrayField(oldField), oldType.ReferencedTypes, _oldTypes);
            var (newKind, newKey, newIsArray, newNested) = Underlying(FieldTypeName(newField), IsArrayField(newField), newType.ReferencedTypes, _newTypes);
            // Stryker disable once logical : joining any of the first four tests with && changes nothing: a kind is composite exactly when its type comes with it, so the kind tests and the null tests say the same
            if (oldKind != Composite || newKind != Composite || oldNested is null || newNested is null || string.Equals(oldKey, newKey, StringComparison.Ordinal))
            {
                // The same type on both sides (its text reads the same), or not two composite types: read through text, as every field was before G-395.
                fields.Add(new CompositeFieldSource(newField.Name, oldField.Name));
                continue;
            }

            // Each level is rebuilt by name however deep it is (G-461). PostgreSQL does not let a composite type contain itself, so a path deeper than the new
            // model has types must go round a cycle. The dependency graph refuses one before this is reached; if one ever got here, it is refused rather than
            // read by position or followed without end.
            // Stryker disable once equality,block,statement,string : unreachable through the pipeline: DependencyAnalyzer throws GraphCycleException for such types first
            if (depth >= _newTypes.Count)
            {
                problems.Add($"its field \"{newField.Name}\" is of the composite type {DisplayName(newNested)}, which contains itself, and PostgreSQL does not allow that");
                fields.Add(new CompositeFieldSource(newField.Name, oldField.Name));
                continue;
            }

            var nested = Row(oldNested, newNested, depth + 1, problems);
            if (oldIsArray || newIsArray)
            {
                if (oldIsArray != newIsArray || !nested.LinesUp)
                {
                    problems.Add($"its field \"{newField.Name}\" is an array of the composite type {DisplayName(oldNested)} that becomes {DisplayName(newNested)}, "
                        + "whose fields do not line up by name and order, and hkmast does not rebuild an array inside a composite value");
                }

                fields.Add(new CompositeFieldSource(newField.Name, oldField.Name));
                continue;
            }

            var nestedType = Resolve(FieldTypeName(newField)!, newType.ReferencedTypes, _newTypes)!;
            fields.Add(new CompositeFieldSource(newField.Name, oldField.Name) { Nested = nested, NestedType = EnumSwapSql.Qualify(nestedType.SchemaName, nestedType.Name) });
        }

        return new CompositeRow([.. oldType.CompositeFields.Select(static field => field.Name)], fields);
    }

    // Stryker disable once conditional : always taking the qualified form changes nothing: every type the model holds names its schema (one written without it is in public)
    private static string DisplayName(TypeDefinition type) => type.SchemaName is null ? type.Name : $"{type.SchemaName}.{type.Name}";

    /// <summary>
    /// A field's type without its array brackets, as the types it references name it: as many as the parse found (G-461), since a type's own name can end
    /// in brackets (<c>"p[1]"</c>); every bracket at the end when there was no parse.
    /// </summary>
    private static string? FieldTypeName(CompositeTypeFieldDefinition field)
    {
        // Stryker disable once nullcoalescing : dropping the RawType fallback changes nothing: a field is kept only when its type text is not blank, and its DataType is that text normalized, never null
        var name = field.DataType ?? field.RawType;
        // Stryker disable once conditional : never taking the null branch changes nothing: a field's DataType is never null (above)
        return name is null ? null : StripArray(name, field.ArrayDimensions ?? int.MaxValue);
    }

    /// <summary>Whether a field is an array: from its parse (G-461), else from brackets at the end of its type's text.</summary>
    private static bool IsArrayField(CompositeTypeFieldDefinition field)
        // Stryker disable once nullcoalescing,string : a field's DataType is never null, and its raw text ends in a bracket exactly when the normalized one does
        => field.ArrayDimensions is { } dimensions ? dimensions > 0 : (field.DataType ?? field.RawType ?? string.Empty).TrimEnd().EndsWith(']');

    /// <summary>A type's name without the array brackets after it (<c>c1[]</c>, <c>c1[3][]</c>), at most <paramref name="dimensions"/> of them.</summary>
    private static string StripArray(string type, int dimensions = int.MaxValue)
    {
        var text = type.TrimEnd();
        for (var stripped = 0; stripped < dimensions && text.EndsWith(']'); stripped++)
        {
            var open = text.LastIndexOf('[');
            // Stryker disable once equality : open <= 0 differs only for a bracket at position 0, and a type's name never starts with one
            if (open < 0)
            {
                break;
            }

            text = text[..open].TrimEnd();
        }

        return text;
    }

    /// <summary>
    /// True when the database's column is of the type <paramref name="typeKey"/>, or an array of it (G-392): its own type, read among the types it references
    /// as <see cref="For"/> reads it, and not a type its default names. A column of a domain over the type is the domain's, not the type's.
    /// </summary>
    public bool IsOfType(ColumnDefinition liveColumn, string typeKey)
    {
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(liveColumn);
        // Stryker disable once statement : the class is internal and every caller passes a value it holds, never null
        ArgumentNullException.ThrowIfNull(typeKey);

        return !string.IsNullOrWhiteSpace(liveColumn.DataType)
            && Resolve(liveColumn.DataType, liveColumn.ReferencedTypes, _oldTypes) is { } type
            && Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(type.Key, typeKey);
    }

    /// <summary>
    /// What a column (or a composite field) holds under its domains: the kind (<c>enum</c>, <c>range</c>, <c>multirange</c>, or <c>composite</c>, null for
    /// anything else), that type's key or name, whether the column or a domain on the way is an array, and the composite type itself.
    /// </summary>
    private static (string? Kind, string? Type, bool IsArray, TypeDefinition? Composite) Underlying(
        string? name,
        bool isArray,
        IReadOnlyList<string> references,
        IReadOnlyDictionary<string, TypeDefinition> types)
    {
        // The whole chain of domains is followed (G-465): PostgreSQL allows any length, and none that loops, so a chain longer than the types are many is not one.
        for (var depth = 0; depth <= types.Count && !string.IsNullOrWhiteSpace(name); depth++)
        {
            var type = Resolve(name, references, types);
            // Stryker disable once conditional : reading the built-in name of a resolved type too changes nothing: a bare name resolves among the column's types only to a type that is not a built-in range (the model reads an unqualified int4range as pg_catalog's), and a qualified one is no built-in name
            var builtIn = type is null ? BuiltInName(name) : null;
            if (builtIn is not null && BuiltInRanges.Contains(builtIn))
            {
                return ("range", builtIn, isArray, null);
            }

            if (builtIn is not null && BuiltInMultiranges.Contains(builtIn))
            {
                // Stryker disable once string : the kind is only compared with another kind, and no other kind is empty
                return ("multirange", builtIn, isArray, null);
            }

            switch (type)
            {
                case { IsEnum: true }:
                    // Stryker disable once string : the kind is only compared with another kind, and no other kind is empty
                    return ("enum", type.Key, isArray, null);
                case { RangeOptions: not null }:
                    return ("range", type.Key, isArray, null);
                case not null when SqlOperation.IsDomain(type):
                    isArray |= type.DomainBaseTypeArrayDimensions > 0;
                    name = type.DomainBaseType;
                    references = type.ReferencedTypes;
                    continue;
                // Stryker disable once equality : the count < 0 form changes nothing: every composite type the model holds is marked IsComposite (the parse and the live read both make it so)
                case { IsComposite: true } or { CompositeFields.Count: > 0 }:
                    return (Composite, type.Key, isArray, type);
                default:
                    // Stryker disable once boolean : the array flag is read only with a kind, and this has none
                    return (null, null, false, null);
            }
        }

        // Stryker disable once boolean : the array flag is read only with a kind, and this has none
        return (null, null, false, null);
    }

    /// <summary>The built-in type a name stands for (<c>int4range</c> for <c>pg_catalog.int4range</c>), or null when it is qualified with another schema.</summary>
    private static string? BuiltInName(string name)
    {
        const string catalog = "pg_catalog.";
        // Stryker disable once conditional : returning a qualified name instead of null changes nothing: the names it is compared with are bare, so it matches none either way
        return name.StartsWith(catalog, StringComparison.Ordinal) ? name[catalog.Length..] : name.Contains('.', StringComparison.Ordinal) ? null : name;
    }

    /// <summary>
    /// The type a column or domain is of, among the types it references (which also hold those its default or check uses): the one of its type's name, and of
    /// its schema when the name is qualified.
    /// </summary>
    private static TypeDefinition? Resolve(string name, IReadOnlyList<string> references, IReadOnlyDictionary<string, TypeDefinition> types)
    {
        var dot = name.LastIndexOf('.');
        // Stryker disable once equality : dot <= 0 differs only for a dot at position 0, and a type's name never starts with one
        var schema = dot < 0 ? null : name[..dot];
        // Stryker disable once equality,conditional : dot <= 0 differs only for a dot at position 0, which a type's name never has; and with no dot, the name from position dot + 1 is the whole name
        var typeName = dot < 0 ? name : name[(dot + 1)..];
        foreach (var reference in references)
        {
            if (types.TryGetValue(reference, out var type)
                && string.Equals(type.Name, typeName, StringComparison.Ordinal)
                && (schema is null || string.Equals(type.SchemaName, schema, StringComparison.Ordinal)))
            {
                return type;
            }
        }

        return null;
    }
}

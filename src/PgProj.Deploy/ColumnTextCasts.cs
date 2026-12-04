using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Semantics;

namespace PgProj.Deploy;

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
    private const int MaxDomainDepth = 16;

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
    public static IReadOnlyDictionary<string, string> Empty { get; } = new Dictionary<string, string>(PgProj.Parser.SqlIdentifiers.NameComparer);

    /// <summary>
    /// The types each side has, by key: the database's (a type the publish changes as it was, one it drops, one it keeps) and the project's (one it changes as it
    /// will be, one it adds, one it keeps). The graph holds the project's version of a type both sides have.
    /// </summary>
    public static ColumnTextCasts From(ChangeSet changes, DependencyGraph graph)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(graph);

        var oldTypes = new Dictionary<string, TypeDefinition>(PgProj.Parser.SqlIdentifiers.NameComparer);
        var newTypes = new Dictionary<string, TypeDefinition>(PgProj.Parser.SqlIdentifiers.NameComparer);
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
        ArgumentNullException.ThrowIfNull(oldTable);
        ArgumentNullException.ThrowIfNull(newTable);

        var oldColumns = oldTable.Columns.ToDictionary(static column => column.Name, PgProj.Parser.SqlIdentifiers.NameComparer);
        Dictionary<string, string>? casts = null;
        foreach (var newColumn in newTable.Columns)
        {
            var oldName = string.IsNullOrWhiteSpace(newColumn.RenamedFrom) || oldColumns.ContainsKey(newColumn.Name) ? newColumn.Name : newColumn.RenamedFrom!;
            if (oldColumns.TryGetValue(oldName, out var oldColumn) && For(oldColumn, newColumn) is { } cast)
            {
                (casts ??= new Dictionary<string, string>(PgProj.Parser.SqlIdentifiers.NameComparer))[newColumn.Name] = cast;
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
        ArgumentNullException.ThrowIfNull(oldColumn);
        ArgumentNullException.ThrowIfNull(newColumn);

        var (oldKind, oldType, oldIsArray, _) = Underlying(oldColumn.DataType, oldColumn.ArrayDimensions > 0, oldColumn.ReferencedTypes, _oldTypes);
        var (newKind, newType, _, _) = Underlying(newColumn.DataType, newColumn.ArrayDimensions > 0, newColumn.ReferencedTypes, _newTypes);
        // A composite type is not bridged through text, where its fields would be matched by position: it is rebuilt by name (CompositeMove, G-395).
        return oldKind is not null && oldKind != Composite && oldKind == newKind && !string.Equals(oldType, newType, StringComparison.Ordinal)
            ? oldIsArray ? "text[]" : "text"
            : null;
    }

    /// <summary>The columns of the table that move from one composite type to another (G-395), each with how its value is rebuilt.</summary>
    public IReadOnlyDictionary<string, CompositeColumnMove> CompositeMovesOf(TableDefinition oldTable, TableDefinition newTable)
    {
        ArgumentNullException.ThrowIfNull(oldTable);
        ArgumentNullException.ThrowIfNull(newTable);

        var oldColumns = oldTable.Columns.ToDictionary(static column => column.Name, PgProj.Parser.SqlIdentifiers.NameComparer);
        Dictionary<string, CompositeColumnMove>? moves = null;
        foreach (var newColumn in newTable.Columns)
        {
            var oldName = string.IsNullOrWhiteSpace(newColumn.RenamedFrom) || oldColumns.ContainsKey(newColumn.Name) ? newColumn.Name : newColumn.RenamedFrom!;
            if (oldColumns.TryGetValue(oldName, out var oldColumn) && CompositeMove(oldColumn, newColumn) is { } move)
            {
                (moves ??= new Dictionary<string, CompositeColumnMove>(PgProj.Parser.SqlIdentifiers.NameComparer))[newColumn.Name] = move;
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
        ArgumentNullException.ThrowIfNull(oldColumn);
        ArgumentNullException.ThrowIfNull(newColumn);

        var (oldKind, oldKey, oldIsArray, oldComposite) = Underlying(oldColumn.DataType, oldColumn.ArrayDimensions > 0, oldColumn.ReferencedTypes, _oldTypes);
        var (newKind, newKey, newIsArray, newComposite) = Underlying(newColumn.DataType, newColumn.ArrayDimensions > 0, newColumn.ReferencedTypes, _newTypes);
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
            ElementType = newColumn.ArrayDimensions > 0 ? StripArray(newColumnType) : EnumSwapSql.Qualify(newComposite.SchemaName, newComposite.Name),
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
        ArgumentNullException.ThrowIfNull(oldType);
        ArgumentNullException.ThrowIfNull(newType);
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
            if (oldKind != Composite || newKind != Composite || oldNested is null || newNested is null || string.Equals(oldKey, newKey, StringComparison.Ordinal)
                || depth >= MaxDomainDepth)
            {
                // The same type on both sides (its text reads the same), or not two composite types: read through text, as every field was before G-395.
                fields.Add(new CompositeFieldSource(newField.Name, oldField.Name));
                continue;
            }

            var nested = Row(oldNested, newNested, depth + 1, problems);
            if (oldIsArray || newIsArray)
            {
                if (oldIsArray != newIsArray || !nested.LinesUp)
                {
                    problems.Add($"its field \"{newField.Name}\" is an array of the composite type {DisplayName(oldNested)} that becomes {DisplayName(newNested)}, "
                        + "whose fields do not line up by name and order, and pgproj does not rebuild an array inside a composite value");
                }

                fields.Add(new CompositeFieldSource(newField.Name, oldField.Name));
                continue;
            }

            var nestedType = Resolve(FieldTypeName(newField)!, newType.ReferencedTypes, _newTypes)!;
            fields.Add(new CompositeFieldSource(newField.Name, oldField.Name) { Nested = nested, NestedType = EnumSwapSql.Qualify(nestedType.SchemaName, nestedType.Name) });
        }

        return new CompositeRow([.. oldType.CompositeFields.Select(static field => field.Name)], fields);
    }

    private static string DisplayName(TypeDefinition type) => type.SchemaName is null ? type.Name : $"{type.SchemaName}.{type.Name}";

    /// <summary>A field's type without its array brackets, as the types it references name it.</summary>
    private static string? FieldTypeName(CompositeTypeFieldDefinition field)
    {
        var name = field.DataType ?? field.RawType;
        return name is null ? null : StripArray(name);
    }

    private static bool IsArrayField(CompositeTypeFieldDefinition field) => (field.DataType ?? field.RawType ?? string.Empty).TrimEnd().EndsWith(']');

    /// <summary>A type's name without the array brackets after it (<c>c1[]</c>, <c>c1[3][]</c>).</summary>
    private static string StripArray(string type)
    {
        var text = type.TrimEnd();
        while (text.EndsWith(']'))
        {
            var open = text.LastIndexOf('[');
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
        ArgumentNullException.ThrowIfNull(liveColumn);
        ArgumentNullException.ThrowIfNull(typeKey);

        return !string.IsNullOrWhiteSpace(liveColumn.DataType)
            && Resolve(liveColumn.DataType, liveColumn.ReferencedTypes, _oldTypes) is { } type
            && PgProj.Parser.SqlIdentifiers.NameComparer.Equals(type.Key, typeKey);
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
        for (var depth = 0; depth < MaxDomainDepth && !string.IsNullOrWhiteSpace(name); depth++)
        {
            var type = Resolve(name, references, types);
            var builtIn = type is null ? BuiltInName(name) : null;
            if (builtIn is not null && BuiltInRanges.Contains(builtIn))
            {
                return ("range", builtIn, isArray, null);
            }

            if (builtIn is not null && BuiltInMultiranges.Contains(builtIn))
            {
                return ("multirange", builtIn, isArray, null);
            }

            switch (type)
            {
                case { IsEnum: true }:
                    return ("enum", type.Key, isArray, null);
                case { RangeOptions: not null }:
                    return ("range", type.Key, isArray, null);
                case not null when SqlOperation.IsDomain(type):
                    isArray |= type.DomainBaseTypeArrayDimensions > 0;
                    name = type.DomainBaseType;
                    references = type.ReferencedTypes;
                    continue;
                case { IsComposite: true } or { CompositeFields.Count: > 0 }:
                    return (Composite, type.Key, isArray, type);
                default:
                    return (null, null, false, null);
            }
        }

        return (null, null, false, null);
    }

    /// <summary>The built-in type a name stands for (<c>int4range</c> for <c>pg_catalog.int4range</c>), or null when it is qualified with another schema.</summary>
    private static string? BuiltInName(string name)
    {
        const string catalog = "pg_catalog.";
        return name.StartsWith(catalog, StringComparison.Ordinal) ? name[catalog.Length..] : name.Contains('.', StringComparison.Ordinal) ? null : name;
    }

    /// <summary>
    /// The type a column or domain is of, among the types it references (which also hold those its default or check uses): the one of its type's name, and of
    /// its schema when the name is qualified.
    /// </summary>
    private static TypeDefinition? Resolve(string name, IReadOnlyList<string> references, IReadOnlyDictionary<string, TypeDefinition> types)
    {
        var dot = name.LastIndexOf('.');
        var schema = dot < 0 ? null : name[..dot];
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

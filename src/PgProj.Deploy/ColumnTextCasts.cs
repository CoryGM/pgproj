using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Semantics;

namespace PgProj.Deploy;

/// <summary>
/// The column moves PostgreSQL has no cast for, which go through text instead (G-389): from one enum type to another, and from one range type to another
/// (multirange to multirange the same), each written as the type itself or as a domain over it. <c>USING c::new</c> fails there with <c>42846</c>;
/// <c>USING c::text::new</c> (<c>c::text[]::new[]</c> for an array) reads each value back by its new type, and a value the new type cannot take (a label it lacks,
/// a bound that does not parse) stops the publish. A move between a type and a domain over it, or to or from a string type, has a cast and keeps it. A composite
/// type is not bridged: through text its fields would be matched by position, not by name.
/// </summary>
internal sealed class ColumnTextCasts
{
    private const int MaxDomainDepth = 16;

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

        var (oldKind, oldType, oldIsArray) = Underlying(oldColumn, _oldTypes);
        var (newKind, newType, _) = Underlying(newColumn, _newTypes);
        return oldKind is not null && oldKind == newKind && !string.Equals(oldType, newType, StringComparison.Ordinal)
            ? oldIsArray ? "text[]" : "text"
            : null;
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
    /// What the column holds under its domains: the kind (<c>enum</c>, <c>range</c>, or <c>multirange</c>, null for anything else), that type's key or name, and
    /// whether the column or a domain on the way is an array.
    /// </summary>
    private static (string? Kind, string? Type, bool IsArray) Underlying(ColumnDefinition column, IReadOnlyDictionary<string, TypeDefinition> types)
    {
        var isArray = column.ArrayDimensions > 0;
        var name = column.DataType;
        var references = column.ReferencedTypes;
        for (var depth = 0; depth < MaxDomainDepth && !string.IsNullOrWhiteSpace(name); depth++)
        {
            var type = Resolve(name, references, types);
            var builtIn = type is null ? BuiltInName(name) : null;
            if (builtIn is not null && BuiltInRanges.Contains(builtIn))
            {
                return ("range", builtIn, isArray);
            }

            if (builtIn is not null && BuiltInMultiranges.Contains(builtIn))
            {
                return ("multirange", builtIn, isArray);
            }

            switch (type)
            {
                case { IsEnum: true }:
                    return ("enum", type.Key, isArray);
                case { RangeOptions: not null }:
                    return ("range", type.Key, isArray);
                case not null when SqlOperation.IsDomain(type):
                    isArray |= type.DomainBaseTypeArrayDimensions > 0;
                    name = type.DomainBaseType;
                    references = type.ReferencedTypes;
                    continue;
                default:
                    return (null, null, false);
            }
        }

        return (null, null, false);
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

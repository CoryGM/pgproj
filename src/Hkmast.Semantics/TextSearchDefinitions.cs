using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// A <c>CREATE TEXT SEARCH DICTIONARY</c> (G-149): a template and its options, in a schema. The options can be changed in place (<c>ALTER TEXT SEARCH DICTIONARY</c>); the
/// template cannot, so a change of template is a drop and a create, which PostgreSQL refuses while a configuration uses the dictionary.
/// </summary>
public sealed record TextSearchDictionaryDefinition(string Key, string Name) : ISemanticNode
{
    public string Kind => "TextSearchDictionary";

    public string? SchemaName { get; init; }

    public IReadOnlyList<string> ReferencedTables { get; init; } = [];

    public IReadOnlyList<string> ReferencedColumns { get; init; } = [];

    public IReadOnlyList<string> ReferencedTypes { get; init; } = [];

    public IReadOnlyList<string> ReferencedFunctions { get; init; } = [];

    public IReadOnlyList<TableDefinition> ResolvedTables { get; init; } = [];

    public IReadOnlyList<ColumnDefinition> ResolvedColumns { get; init; } = [];

    public IReadOnlyList<TypeDefinition> ResolvedTypes { get; init; } = [];

    public IReadOnlyList<FunctionDefinition> ResolvedFunctions { get; init; } = [];

    public SqlNode? DeclarationNode { get; init; }

    /// <summary>The template as written (<c>snowball</c>, <c>pg_catalog.simple</c>).</summary>
    public string? Template { get; init; }

    /// <summary>The options as written, by lower-case name, after the project's own <c>ALTER TEXT SEARCH DICTIONARY</c> statements.</summary>
    public IReadOnlyDictionary<string, string> Options { get; init; } = new Dictionary<string, string>();

    /// <summary>The template in comparison form: <c>pg_catalog.</c> left off, lower case.</summary>
    public string? NormalizedTemplate { get; init; }

    /// <summary>The <c>COMMENT ON TEXT SEARCH DICTIONARY</c> text; null when there is none (G-154).</summary>
    public string? Comment { get; init; }

    public bool IsRecovered { get; set; }

    public bool HasErrors { get; set; }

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

/// <summary>
/// A <c>CREATE TEXT SEARCH CONFIGURATION</c> (G-149): which dictionaries handle each kind of token a parser finds. It is made with a parser or as a copy of another
/// configuration; its mappings are what the project's <c>ALTER TEXT SEARCH CONFIGURATION ... MAPPING</c> statements make of it. A copy starts with the source's mappings,
/// which are not known without the server, so for a copy only the mappings the project states are compared (<see cref="IsCopy"/>).
/// </summary>
public sealed record TextSearchConfigurationDefinition(string Key, string Name) : ISemanticNode
{
    public string Kind => "TextSearchConfiguration";

    public string? SchemaName { get; init; }

    public IReadOnlyList<string> ReferencedTables { get; init; } = [];

    public IReadOnlyList<string> ReferencedColumns { get; init; } = [];

    public IReadOnlyList<string> ReferencedTypes { get; init; } = [];

    public IReadOnlyList<string> ReferencedFunctions { get; init; } = [];

    public IReadOnlyList<TableDefinition> ResolvedTables { get; init; } = [];

    public IReadOnlyList<ColumnDefinition> ResolvedColumns { get; init; } = [];

    public IReadOnlyList<TypeDefinition> ResolvedTypes { get; init; } = [];

    public IReadOnlyList<FunctionDefinition> ResolvedFunctions { get; init; } = [];

    public SqlNode? DeclarationNode { get; init; }

    /// <summary>The parser as written (<c>pg_catalog.default</c>); null for a copy.</summary>
    public string? Parser { get; init; }

    /// <summary>The configuration copied, as written; null when a parser is named.</summary>
    public string? CopyFrom { get; init; }

    public bool IsCopy => !string.IsNullOrWhiteSpace(CopyFrom);

    /// <summary>
    /// The dictionaries tried for each token type (lower case), as written, in order. For a copy, a token type the project drops is present with no dictionaries, since the
    /// source's mapping for it is not known to be absent.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Mappings { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    public string? NormalizedParser { get; init; }

    public string? NormalizedCopyFrom { get; init; }

    /// <summary>The <c>COMMENT ON TEXT SEARCH CONFIGURATION</c> text; null when there is none (G-154).</summary>
    public string? Comment { get; init; }

    /// <summary><see cref="Mappings"/> with each dictionary in comparison form (<see cref="TextSearchNames.BuiltIn"/>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> NormalizedMappings { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    public bool IsRecovered { get; set; }

    public bool HasErrors { get; set; }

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

/// <summary>How a text search object is named (G-149): which one a name written without a schema is, and the form two spellings of a name share.</summary>
public static class TextSearchNames
{
    /// <summary>
    /// The languages PostgreSQL ships a configuration (<c>english</c>) and a dictionary (<c>english_stem</c>) for in every version hkmast supports; <c>simple</c> is
    /// both. One a later version adds (<c>estonian</c>, PostgreSQL 18) is not here: before it, the name is the project's.
    /// </summary>
    private static readonly HashSet<string> Languages = new(StringComparer.Ordinal)
    {
        "arabic", "armenian", "basque", "catalan", "danish", "dutch", "english", "finnish", "french", "german", "greek", "hindi", "hungarian", "indonesian", "irish",
        "italian", "lithuanian", "nepali", "norwegian", "portuguese", "romanian", "russian", "serbian", "spanish", "swedish", "tamil", "turkish", "yiddish",
    };

    /// <summary>True for a dictionary, or a configuration, that PostgreSQL ships.</summary>
    public static bool IsBuiltIn(string name, bool dictionary)
    {
        ArgumentNullException.ThrowIfNull(name);
        const string Suffix = "_stem";
        return name == "simple"
            || (dictionary
                ? name.EndsWith(Suffix, StringComparison.Ordinal) && Languages.Contains(name[..^Suffix.Length])
                : Languages.Contains(name));
    }

    /// <summary>
    /// A dictionary's or configuration's name as PostgreSQL finds it along <paramref name="searchPath"/> (G-500): one written without a schema becomes <c>schema.name</c>
    /// when the first schema that has it is one of the project's, so the deployed SQL finds it whatever the deploying session's path is, and it compares with what the
    /// database reports. PostgreSQL looks in <c>pg_catalog</c> first unless the path names it. A built-in, a name not found on the path, and one written with its schema
    /// are left as written. <paramref name="copyKey"/> is the key of the configuration a <c>COPY</c> makes, which does not exist yet when its source is looked up.
    /// </summary>
    internal static string Resolve(DatabaseModel model, IReadOnlyList<string> searchPath, string name, bool dictionary, string? copyKey = null)
    {
        if (SqlIdentifiers.SplitKey(name) is not [var bare])
        {
            return name;
        }

        foreach (var schema in searchPath.Contains("pg_catalog", StringComparer.Ordinal) ? searchPath : searchPath.Prepend("pg_catalog"))
        {
            if (schema == "pg_catalog" && IsBuiltIn(bare, dictionary))
            {
                return name;
            }

            var key = dictionary ? DatabaseModel.CreateTextSearchDictionaryKey(schema, bare) : DatabaseModel.CreateTextSearchConfigurationKey(schema, bare);
            if (key != copyKey && (dictionary ? model.TextSearchDictionaries.ContainsKey(key) : model.TextSearchConfigurations.ContainsKey(key)))
            {
                return DatabaseModel.CreateKey(schema, bare);
            }
        }

        return name;
    }

    /// <summary>
    /// A parser, template, dictionary, or configuration name in the form two spellings share: <c>pg_catalog.</c> left off, which a live read writes and a project
    /// usually does not. Compared exactly, as PostgreSQL compares names (G-206).
    /// </summary>
    public static string BuiltIn(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? string.Empty
            : name.Trim().StartsWith("pg_catalog.", StringComparison.Ordinal) ? name.Trim()["pg_catalog.".Length..] : name.Trim();
}

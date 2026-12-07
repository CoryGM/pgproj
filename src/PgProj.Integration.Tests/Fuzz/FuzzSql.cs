using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using PgProj.Parser;

namespace PgProj.Integration.Tests.Fuzz;

/// <summary>A project's SQL files for the fuzzer (G-419): each file's path under the project directory, with <c>/</c>, and its text.</summary>
internal sealed record FuzzProject(ImmutableSortedDictionary<string, string> Files)
{
    public FuzzProject With(string path, string text) => new(Files.SetItem(path, text));

    /// <summary>Every <c>.sql</c> file under <paramref name="directory"/> (the project's own files: the directory is a copy of a project).</summary>
    public static FuzzProject Read(string directory)
        => new(Directory.EnumerateFiles(directory, "*.sql", SearchOption.AllDirectories)
            .ToImmutableSortedDictionary(
                path => Path.GetRelativePath(directory, path).Replace('\\', '/'),
                path => File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal),
                StringComparer.Ordinal));

    /// <summary>Writes the files over the copy in <paramref name="directory"/>.</summary>
    public void Write(string directory)
    {
        foreach (var (path, text) in Files)
        {
            var full = Path.Combine(directory, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
    }

    /// <summary>The files joined in path order, as one script for <c>psql</c>.</summary>
    public string Joined() => string.Join("\n", Files.Values);
}

/// <summary>
/// One statement of a file as PgQuery parsed it: where it is in the file's text (characters, not counting its <c>;</c>), its node, and the tokens of
/// PostgreSQL's own lexer, without comments. The fuzzer finds what it edits from these, so an edit never depends on a hand-written reading of SQL.
/// </summary>
internal sealed class FuzzStatement
{
    private readonly int[] _charOfByte;

    public FuzzStatement(string path, string text, int start, int end, string kind, JsonElement node, int[] charOfByte)
    {
        Path = path;
        FileText = text;
        Start = start;
        End = end;
        Kind = kind;
        Node = node;
        _charOfByte = charOfByte;
        Tokens = (SqlLexer.Tokens(text[start..end]) ?? [])
            .Where(token => !SqlLexer.IsComment(text.AsSpan(start + token.Start, token.End - token.Start)))
            .Select(token => (start + token.Start, start + token.End))
            .ToArray();
    }

    public string Path { get; }

    public string FileText { get; }

    public int Start { get; }

    public int End { get; }

    /// <summary>The node's type, such as <c>CreateStmt</c>.</summary>
    public string Kind { get; }

    public JsonElement Node { get; }

    /// <summary>The tokens as character ranges in the file's text.</summary>
    public IReadOnlyList<(int Start, int End)> Tokens { get; }

    public string Token(int index) => FileText[Tokens[index].Start..Tokens[index].End];

    /// <summary>The character index in the file of a parse-tree <c>location</c>, which PgQuery gives in bytes.</summary>
    public int CharAt(int byteLocation) => _charOfByte[Math.Clamp(byteLocation, 0, _charOfByte.Length - 1)];

    /// <summary>The character index after the statement's <c>;</c>, or its end when it has none.</summary>
    public int AfterSemicolon()
    {
        var index = End;
        while (index < FileText.Length && char.IsWhiteSpace(FileText[index]))
        {
            index++;
        }

        return index < FileText.Length && FileText[index] == ';' ? index + 1 : End;
    }

    /// <summary>Each token's paren depth within the statement (the depth before the token: an opening paren is at the depth outside it).</summary>
    public int[] Depths()
    {
        var depths = new int[Tokens.Count];
        var depth = 0;
        for (var i = 0; i < Tokens.Count; i++)
        {
            var token = Token(i);
            if (token == ")")
            {
                depth--;
            }

            depths[i] = depth;
            if (token == "(")
            {
                depth++;
            }
        }

        return depths;
    }

    /// <summary>Every statement of <paramref name="text"/>; null when PgQuery refuses it or the parser changed the text it parsed.</summary>
    public static IReadOnlyList<FuzzStatement>? Parse(string path, string text)
    {
        var tree = new PgQueryParser().Parse(text);
        if (tree.HasErrors || tree.RawJsonAst is null || !string.Equals(tree.Sql, text, StringComparison.Ordinal))
        {
            return null;
        }

        var charOfByte = CharOfByte(text);
        using var document = PgQueryJson.Parse(tree.RawJsonAst);
        var statements = new List<FuzzStatement>();
        if (!document.RootElement.TryGetProperty("stmts", out var stmts))
        {
            return statements;
        }

        foreach (var raw in stmts.EnumerateArray())
        {
            var location = raw.TryGetProperty("stmt_location", out var l) ? l.GetInt32() : 0;
            var length = raw.TryGetProperty("stmt_len", out var n) ? n.GetInt32() : charOfByte.Length - 1 - location;
            var node = raw.GetProperty("stmt").EnumerateObject().First();
            statements.Add(new FuzzStatement(
                path, text, charOfByte[location], charOfByte[Math.Min(location + length, charOfByte.Length - 1)], node.Name, node.Value.Clone(), charOfByte));
        }

        return statements;
    }

    private static int[] CharOfByte(string text)
    {
        var map = new int[Encoding.UTF8.GetByteCount(text) + 1];
        var bytes = 0;
        var chars = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            for (var b = 0; b < rune.Utf8SequenceLength; b++)
            {
                map[bytes + b] = chars;
            }

            bytes += rune.Utf8SequenceLength;
            chars += rune.Utf16SequenceLength;
        }

        map[bytes] = chars;
        return map;
    }
}

/// <summary>Reading PgQuery's JSON nodes.</summary>
internal static class FuzzJson
{
    public static string? Str(this JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static int? Int(this JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetInt32() : null;

    public static bool Bool(this JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    public static JsonElement? Obj(this JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) ? value : null;

    public static IEnumerable<JsonElement> Arr(this JsonElement element, string property)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];

    /// <summary>The one property of a wrapped node (<c>{"ColumnDef": {...}}</c>), with its name.</summary>
    public static (string Kind, JsonElement Node) Unwrap(this JsonElement element)
    {
        var property = element.EnumerateObject().First();
        return (property.Name, property.Value);
    }

    /// <summary>The names of a list of <c>String</c> nodes (a qualified name, a type's names).</summary>
    public static IReadOnlyList<string> Names(this JsonElement element, string property)
        => element.Arr(property).Select(static name => name.Obj("String")?.Str("sval") ?? string.Empty).ToArray();

    /// <summary>A <c>RangeVar</c>'s name as written: <c>schema.name</c> or <c>name</c>.</summary>
    public static string Relation(this JsonElement rangeVar)
        => rangeVar.Str("schemaname") is { } schema ? $"{schema}.{rangeVar.Str("relname")}" : rangeVar.Str("relname") ?? string.Empty;
}

using System.Text.RegularExpressions;

namespace PgProj.Semantics;

/// <summary>
/// The objects an expression names in a string literal, which PostgreSQL resolves when the statement holding it is created (G-173, G-373, G-386): a sequence
/// by <c>nextval('s.seq')</c> (<c>currval</c>, <c>setval</c>), and what an object identifier type's literal names: <c>'s.t'::regclass</c>,
/// <c>CAST('s.t' AS regclass)</c> and <c>regclass 's.t'</c>. Read from the text of an expression, so the dependency graph and the missing-reference check read one
/// thing.
/// </summary>
public static class ObjectNameLiterals
{
    private const string RegTypes = "regclass|regtype|regprocedure|regproc|regoperator|regoper|regcollation|regdictionary";

    // A sequence is named by a string literal: nextval('s.seq'), or any 'name'::regclass (which is what PostgreSQL
    // itself writes back, nextval('s.seq'::regclass)).
    private static readonly Regex SequenceCallRegex = new(
        @"\b(?:nextval|currval|setval)\s*\(\s*'(?<name>(?:''|[^'])*)'",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // A name given to an object identifier type: 'name'::regclass (what PostgreSQL itself writes back), CAST('name' AS regclass), or regclass 'name' (G-373).
    private static readonly Regex[] RegLiteralRegexes =
    [
        new(@"'(?<name>(?:''|[^'])*)'\s*::\s*(?:pg_catalog\s*\.\s*)?(?<kind>" + RegTypes + @")\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"\bCAST\s*\(\s*'(?<name>(?:''|[^'])*)'\s+AS\s+(?:pg_catalog\s*\.\s*)?(?<kind>" + RegTypes + @")\s*\)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"(?<![\w.])(?:pg_catalog\s*\.\s*)?(?<kind>" + RegTypes + @")\s+'(?<name>(?:''|[^'])*)'", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    ];

    /// <summary>The names <c>nextval</c>, <c>currval</c> and <c>setval</c> are given in <paramref name="text"/>, unquoted.</summary>
    public static IEnumerable<string> SequenceCalls(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        foreach (Match match in SequenceCallRegex.Matches(text))
        {
            yield return LiteralName(match);
        }
    }

    /// <summary>The names given to an object identifier type in <paramref name="text"/>, with the type in lower case (<c>regclass</c>), the name unquoted.</summary>
    public static IEnumerable<(string Kind, string Name)> Identifiers(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        foreach (var regex in RegLiteralRegexes)
        {
            foreach (Match match in regex.Matches(text))
            {
                yield return (match.Groups["kind"].Value.ToLowerInvariant(), LiteralName(match));
            }
        }
    }

    /// <summary>
    /// The contents of every string literal in <paramref name="text"/>, with <c>''</c> read as <c>'</c> and nothing else changed (G-410). A name a literal holds is then read
    /// with <see cref="PgProj.Parser.SqlIdentifiers.SplitQualifiedName"/>, which is how PostgreSQL reads a <c>regconfig</c> literal: an unquoted part folds to lower case and a
    /// quoted part keeps its case.
    /// </summary>
    public static IEnumerable<string> StringLiterals(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        foreach (Match match in StringLiteralRegex.Matches(text))
        {
            yield return match.Groups["text"].Value.Replace("''", "'", StringComparison.Ordinal);
        }
    }

    private static readonly Regex StringLiteralRegex = new(@"'(?<text>(?:''|[^'])*)'", RegexOptions.Compiled);

    private static string LiteralName(Match match)
        => match.Groups["name"].Value.Replace("''", "'", StringComparison.Ordinal).Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
}

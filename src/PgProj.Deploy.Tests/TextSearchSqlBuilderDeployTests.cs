// G-459 (package P6)
using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// The text search statements the other text search tests leave out (G-149): options and mappings written in name order, mappings grouped only when their
/// dictionaries are the same, a copy's dropped mappings, a removed comment, names and values that need quoting, and an alter with nothing to do.
/// </summary>
[TestClass]
public sealed class TextSearchSqlBuilderDeployTests
{
    private const string Dictionaries =
        "CREATE SCHEMA bpublic; CREATE TEXT SEARCH DICTIONARY public.a (TEMPLATE = simple); CREATE TEXT SEARCH DICTIONARY public.ab (TEMPLATE = simple); "
        + "CREATE TEXT SEARCH DICTIONARY public.bc (TEMPLATE = simple); CREATE TEXT SEARCH DICTIONARY public.c (TEMPLATE = simple); "
        + "CREATE TEXT SEARCH DICTIONARY bpublic.c (TEMPLATE = simple); ";

    private const string Parsed = "CREATE TEXT SEARCH CONFIGURATION public.cfg (PARSER = \"default\"); ";

    private const string Copied = "CREATE TEXT SEARCH CONFIGURATION public.cfg (COPY = english); ";

    [TestMethod]
    public void ChangedOptionsAreWrittenInNameOrderWithTheirValuesQuoted()
    {
        Assert.AreEqual(
            "ALTER TEXT SEARCH DICTIONARY \"public\".\"d\" (language = 'german', stopwords = 'it''s');\nCOMMENT ON TEXT SEARCH DICTIONARY \"public\".\"d\" IS NULL;",
            Script(
                "CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = snowball, language = english, stopwords = english); COMMENT ON TEXT SEARCH DICTIONARY public.d IS 'x';",
                "CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = snowball, language = german, stopwords = 'it''s');"));
    }

    [TestMethod]
    public void OnlyAnAddedOptionIsWritten()
    {
        Assert.AreEqual(
            "ALTER TEXT SEARCH DICTIONARY \"public\".\"d\" (stopwords = 'english');",
            Script("CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple, accept = false);", "CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple, accept = false, stopwords = english);"));
    }

    [TestMethod]
    public void RemovedOptionsAreWrittenInNameOrder()
    {
        Assert.AreEqual(
            "ALTER TEXT SEARCH DICTIONARY \"public\".\"d\" (accept, stopwords);",
            Script("CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple, accept = false, stopwords = english);", "CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple);"));
    }

    [TestMethod]
    public void ANameWithAQuoteIsQuotedWithTheQuoteDoubled()
    {
        Assert.AreEqual("DROP TEXT SEARCH DICTIONARY \"public\".\"x\"\"y\";", Script("CREATE TEXT SEARCH DICTIONARY public.\"x\"\"y\" (TEMPLATE = simple);", string.Empty));
    }

    [TestMethod]
    public void ANewConfigurationGroupsOnlyTokensWithTheSameDictionariesInTheOrderOfThoseDictionaries()
    {
        // public.ab with public.c and public.a with bpublic.c would read alike were the names run together.
        Assert.AreEqual(
            "CREATE TEXT SEARCH CONFIGURATION \"public\".\"cfg\" (PARSER = \"default\");\n"
            + "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ADD MAPPING FOR \"email\" WITH \"public\".\"a\", \"bpublic\".\"c\";\n"
            + "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ADD MAPPING FOR \"url\", \"word\" WITH \"public\".\"ab\", \"public\".\"c\";\n"
            + "COMMENT ON TEXT SEARCH CONFIGURATION \"public\".\"cfg\" IS 'it''s';",
            Script(
                Dictionaries,
                Dictionaries + Parsed + Map("ADD", "word", "ab, c") + Map("ADD", "email", "a, bpublic.c") + Map("ADD", "url", "ab, c") + "COMMENT ON TEXT SEARCH CONFIGURATION public.cfg IS 'it''s';"));
    }

    [TestMethod]
    public void AParsedConfigurationsDroppedMappingIsNotWritten()
    {
        Assert.AreEqual(
            "CREATE TEXT SEARCH CONFIGURATION \"public\".\"cfg\" (PARSER = \"default\");\nALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ADD MAPPING FOR \"word\" WITH \"public\".\"a\";",
            Script(Dictionaries, Dictionaries + Parsed + Map("ADD", "word", "a") + "ALTER TEXT SEARCH CONFIGURATION public.cfg DROP MAPPING FOR email;"));
    }

    [TestMethod]
    public void ACopysDroppedMappingsAreWrittenInNameOrderAndOnlyWhenThereAreAny()
    {
        Assert.AreEqual(
            "CREATE TEXT SEARCH CONFIGURATION \"public\".\"cfg\" (COPY = \"english\");\nALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" DROP MAPPING IF EXISTS FOR \"email\", \"url\";",
            Script(string.Empty, Copied + "ALTER TEXT SEARCH CONFIGURATION public.cfg DROP MAPPING FOR url; ALTER TEXT SEARCH CONFIGURATION public.cfg DROP MAPPING FOR email;"));
        Assert.AreEqual("CREATE TEXT SEARCH CONFIGURATION \"public\".\"cfg\" (COPY = \"english\");", Script(string.Empty, Copied));
    }

    [TestMethod]
    public void AlteredMappingsAreAddedAndAlteredGroupByGroupInOrder()
    {
        Assert.AreEqual(
            "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ADD MAPPING FOR \"file\" WITH \"public\".\"a\", \"bpublic\".\"c\";\n"
            + "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ADD MAPPING FOR \"int\" WITH \"public\".\"ab\", \"public\".\"c\";\n"
            + "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ALTER MAPPING FOR \"url\", \"word\" WITH \"public\".\"a\", \"bpublic\".\"c\";\n"
            + "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ALTER MAPPING FOR \"email\", \"host\" WITH \"public\".\"ab\", \"public\".\"c\";",
            Script(
                Dictionaries + Parsed + Map("ADD", "word, email, url, host", "bc"),
                Dictionaries + Parsed + Map("ADD", "word, url", "a, bpublic.c") + Map("ADD", "email, host", "ab, c") + Map("ADD", "file", "a, bpublic.c") + Map("ADD", "int", "ab, c")));
    }

    [TestMethod]
    public void MappingsAParsedConfigurationNoLongerHasAreDroppedInNameOrder()
    {
        Assert.AreEqual(
            "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" DROP MAPPING FOR \"email\", \"url\";",
            Script(Dictionaries + Parsed + Map("ADD", "word, email, url", "a"), Dictionaries + Parsed + Map("ADD", "word", "a")));
    }

    [TestMethod]
    public void AMappingAParsedConfigurationDroppedIsNotDroppedAgain()
    {
        Assert.AreEqual(
            "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ALTER MAPPING FOR \"word\" WITH \"public\".\"bc\";",
            Script(
                Dictionaries + Parsed + Map("ADD", "word", "a") + "ALTER TEXT SEARCH CONFIGURATION public.cfg DROP MAPPING FOR email;",
                Dictionaries + Parsed + Map("ADD", "word", "bc")));
    }

    [TestMethod]
    public void MappingsACopyNowDropsAreDroppedInNameOrder()
    {
        Assert.AreEqual(
            "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" DROP MAPPING FOR \"email\", \"url\";",
            Script(
                Dictionaries + Copied + "ALTER TEXT SEARCH CONFIGURATION public.cfg ALTER MAPPING FOR email, url WITH a;",
                Dictionaries + Copied + "ALTER TEXT SEARCH CONFIGURATION public.cfg DROP MAPPING FOR url; ALTER TEXT SEARCH CONFIGURATION public.cfg DROP MAPPING FOR email;"));
    }

    [TestMethod]
    public void AMappingACopyAlreadyDroppedIsNotDroppedAgain()
    {
        const string dropped = "ALTER TEXT SEARCH CONFIGURATION public.cfg DROP MAPPING FOR email;";

        Assert.AreEqual(
            "ALTER TEXT SEARCH CONFIGURATION \"public\".\"cfg\" ADD MAPPING FOR \"word\" WITH \"public\".\"a\";",
            Script(Dictionaries + Copied + dropped, Dictionaries + Copied + dropped + "ALTER TEXT SEARCH CONFIGURATION public.cfg ALTER MAPPING FOR word WITH a;"));
    }

    [TestMethod]
    public void ARemovedConfigurationCommentIsCleared()
    {
        Assert.AreEqual(
            "COMMENT ON TEXT SEARCH CONFIGURATION \"public\".\"cfg\" IS NULL;",
            Script(Parsed + "COMMENT ON TEXT SEARCH CONFIGURATION public.cfg IS 'x';", Parsed));
    }

    [TestMethod]
    public void AChangedConfigurationCommentIsWritten()
    {
        Assert.AreEqual(
            "COMMENT ON TEXT SEARCH CONFIGURATION \"public\".\"cfg\" IS 'y';",
            Script(Parsed + "COMMENT ON TEXT SEARCH CONFIGURATION public.cfg IS 'x';", Parsed + "COMMENT ON TEXT SEARCH CONFIGURATION public.cfg IS 'y';"));
    }

    [TestMethod]
    public void AConfigurationWithoutAParserOrACopyIsGivenTheDefaultParser()
    {
        var configuration = new TextSearchConfigurationDefinition("public.cfg", "cfg") { SchemaName = "public" };

        Assert.AreEqual(
            "CREATE TEXT SEARCH CONFIGURATION \"public\".\"cfg\" (PARSER = \"pg_catalog\".\"default\");",
            new CreateOperation { NodeId = configuration.Key, NodeKind = ChangeNodeKind.TextSearchConfiguration, Node = configuration }.GenerateSql());
    }

    [TestMethod]
    public void AnAlterWithNothingToChangeSaysSo()
    {
        var dictionary = new TextSearchDictionaryDefinition("d", "d") { Template = "simple" };
        var configuration = new TextSearchConfigurationDefinition("c", "c") { Parser = "default" };

        Assert.AreEqual("-- Nothing to change in text search dictionary \"d\".", Alter(dictionary, ChangeNodeKind.TextSearchDictionary));
        Assert.AreEqual("-- Nothing to change in text search configuration \"c\".", Alter(configuration, ChangeNodeKind.TextSearchConfiguration));
    }

    private static string Alter(ISemanticNode node, ChangeNodeKind kind)
        => new AlterOperation
        {
            NodeId = node.Key,
            NodeKind = kind,
            Change = new ModifiedChange { NodeId = node.Key, NodeKind = kind, OldNode = node, NewNode = node, Details = [] },
        }.GenerateSql();

    private static string Map(string verb, string tokens, string dictionaries) => $"ALTER TEXT SEARCH CONFIGURATION public.cfg {verb} MAPPING FOR {tokens} WITH {dictionaries}; ";

    private static string Script(string oldSql, string newSql)
    {
        var oldModel = Build(oldSql);
        var newModel = Build(newSql);
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
        return string.Join(
            "\n",
            batch.Operations
                .Where(static operation => operation is not SchemaCreateOperation)
                .Select(static operation => operation.GenerateSql().Trim().ReplaceLineEndings("\n"))
                .Where(static sql => sql.Length > 0));
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-500: a mapping's dictionary and the configuration in <c>COPY</c>, written without a schema, are the first the project's <c>searchPath</c> finds, a built-in one before the
/// project's, as in PostgreSQL. They were looked for in the configuration's own schema, so <c>publish</c> could map another dictionary than PostgreSQL does.
/// </summary>
[TestClass]
public sealed class SearchPathTextSearchNameTests
{
    private const string Named = "CREATE TEXT SEARCH DICTIONARY {0}.di (TEMPLATE = simple); CREATE TEXT SEARCH CONFIGURATION {0}.src (PARSER = default); ";

    private const string Uses = """
        CREATE TEXT SEARCH CONFIGURATION {0}.cf (PARSER = default);
        ALTER TEXT SEARCH CONFIGURATION {0}.cf ADD MAPPING FOR word WITH di, simple;
        CREATE TEXT SEARCH CONFIGURATION {0}.cp (COPY = src);
        """;

    [TestMethod]
    [DataRow(new[] { "app", "public" }, new[] { "public", "app" }, "app", DisplayName = "in both, the first of the path")]
    [DataRow(new[] { "public", "app" }, new[] { "public", "app" }, "public", DisplayName = "in both, public first")]
    [DataRow(new[] { "app", "public" }, new[] { "public" }, "public", DisplayName = "in the later one alone")]
    [DataRow(new[] { "public", "app" }, new[] { "app" }, "app", DisplayName = "in a later one than public")]
    [DataRow(new[] { "public" }, new[] { "public" }, "public", DisplayName = "the default path")]
    public void ANameIsTheObjectThePathFindsWhateverTheConfigurationsSchema(string[] searchPath, string[] declaredIn, string found)
    {
        foreach (var configurationSchema in new[] { "public", "app" })
        {
            var model = Build(string.Concat(declaredIn.Select(static schema => For(Named, schema))) + For(Uses, configurationSchema), searchPath);

            Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
            var mapped = Configuration(model, configurationSchema, "cf");
            CollectionAssert.AreEqual(new[] { found + ".di", "simple" }, mapped.Mappings["word"].ToArray());
            CollectionAssert.AreEqual(new[] { found + ".di", "simple" }, mapped.NormalizedMappings["word"].ToArray());
            Assert.AreEqual(found + ".src", Configuration(model, configurationSchema, "cp").CopyFrom);
            Assert.AreEqual(found + ".src", Configuration(model, configurationSchema, "cp").NormalizedCopyFrom);
        }
    }

    [TestMethod]
    [DataRow(new[] { "app", "public" }, "", DisplayName = "pg_catalog is searched first")]
    [DataRow(new[] { "app", "pg_catalog" }, "app.", DisplayName = "unless the path names it later")]
    public void ABuiltInNameIsTheBuiltInOne(string[] searchPath, string qualifier)
    {
        var model = Build(
            """
            CREATE TEXT SEARCH DICTIONARY app.simple (TEMPLATE = simple);
            CREATE TEXT SEARCH DICTIONARY app.english_stem (TEMPLATE = simple);
            CREATE TEXT SEARCH CONFIGURATION app.english (PARSER = default);
            CREATE TEXT SEARCH CONFIGURATION app.cf (PARSER = default);
            ALTER TEXT SEARCH CONFIGURATION app.cf ADD MAPPING FOR word WITH english_stem, simple;
            CREATE TEXT SEARCH CONFIGURATION app.cp (COPY = english);
            """,
            searchPath);

        CollectionAssert.AreEqual(new[] { qualifier + "english_stem", qualifier + "simple" }, Configuration(model, "app", "cf").NormalizedMappings["word"].ToArray());
        Assert.AreEqual(qualifier + "english", Configuration(model, "app", "cp").NormalizedCopyFrom);
    }

    [TestMethod]
    public void ACopyIsNotItsOwnSource()
    {
        var model = Build("CREATE TEXT SEARCH CONFIGURATION public.src (PARSER = default); CREATE TEXT SEARCH CONFIGURATION app.src (COPY = src);", ["app", "public"]);

        Assert.AreEqual("public.src", Configuration(model, "app", "src").CopyFrom);
    }

    [TestMethod]
    public void ANameOnlyOffThePathIsAnErrorThatSaysWhereItIs()
    {
        var model = Build(For(Named, "app") + For(Uses, "app"), ["public"]);

        CollectionAssert.AreEquivalent(
            new[]
            {
                "Text search configuration 'app.cf' references the text search dictionary 'di' without a schema, and it is not on the search path (public): it is in schema 'app'. PostgreSQL will not find it. Write it as app.di, or add app to \"searchPath\" in hkmast.json.",
                "Text search configuration 'app.cp' references the text search configuration 'src' without a schema, and it is not on the search path (public): it is in schema 'app'. PostgreSQL will not find it. Write it as app.src, or add app to \"searchPath\" in hkmast.json.",
            },
            model.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
        Assert.IsTrue(model.HasErrors);
    }

    [TestMethod]
    [DataRow("simple", true, true)]
    [DataRow("simple", false, true)]
    [DataRow("english_stem", true, true)]
    [DataRow("english_stem", false, false)]
    [DataRow("english", true, false)]
    [DataRow("english", false, true)]
    [DataRow("my_stem", true, false)]
    public void ABuiltInIsOfItsKind(string name, bool dictionary, bool expected)
        => Assert.AreEqual(expected, TextSearchNames.IsBuiltIn(name, dictionary));

    private static string For(string sql, string schema) => sql.Replace("{0}", schema, StringComparison.Ordinal);

    private static TextSearchConfigurationDefinition Configuration(DatabaseModel model, string schema, string name)
        => model.TextSearchConfigurations[DatabaseModel.CreateTextSearchConfigurationKey(schema, name)];

    private static DatabaseModel Build(string sql, string[] searchPath)
        => new SemanticPipeline().Execute([new PgQueryParser(searchPath[0]).Parse(sql) with { FilePath = "/a.sql" }], ["public", "app"], searchPath: searchPath);
}

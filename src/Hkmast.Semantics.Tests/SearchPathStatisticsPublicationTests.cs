using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-498: the table of <c>CREATE STATISTICS</c>, <c>CREATE PUBLICATION</c> and <c>ALTER PUBLICATION</c>, and the object of <c>ALTER TEXT SEARCH</c>, written without a schema
/// are the first the project's <c>searchPath</c> finds. They were left in the path's first schema, so <c>publish</c> failed with <c>42P01</c>, and the <c>ALTER</c> was ignored.
/// </summary>
[TestClass]
public sealed class SearchPathStatisticsPublicationTests
{
    private const string Objects = """
        CREATE TABLE {0}.t (id int PRIMARY KEY, a int, b int);
        CREATE TABLE {0}.u (id int PRIMARY KEY);
        CREATE TABLE {0}.w (id int PRIMARY KEY);
        CREATE TEXT SEARCH DICTIONARY {0}.di (TEMPLATE = simple);
        CREATE TEXT SEARCH CONFIGURATION {0}.cf (PARSER = default);

        """;

    private const string References = """
        CREATE STATISTICS st ON a, b FROM t;
        CREATE PUBLICATION pu FOR TABLE t, w;
        ALTER PUBLICATION pu ADD TABLE u;
        ALTER PUBLICATION pu DROP TABLE w;
        ALTER TEXT SEARCH DICTIONARY di (accept = false);
        ALTER TEXT SEARCH CONFIGURATION cf ADD MAPPING FOR word WITH simple;
        """;

    [TestMethod]
    [DataRow(new[] { "app", "public" }, new[] { "app" }, "app", DisplayName = "in the path's first schema")]
    [DataRow(new[] { "app", "public" }, new[] { "public" }, "public", DisplayName = "in a later one")]
    [DataRow(new[] { "public", "app" }, new[] { "app" }, "app", DisplayName = "in a later one than public")]
    [DataRow(new[] { "app", "public" }, new[] { "public", "app" }, "app", DisplayName = "in both, the first")]
    public void AnUnqualifiedNameIsTheObjectThePathFinds(string[] searchPath, string[] declaredIn, string found)
    {
        foreach (var defaultSchema in new[] { "public", searchPath[0] }.Distinct())
        {
            var model = Build(string.Concat(declaredIn.Select(static schema => Objects.Replace("{0}", schema, StringComparison.Ordinal))) + References, defaultSchema, searchPath);

            Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
            var statistics = model.Statistics.Values.Single();
            Assert.AreEqual(found, statistics.TableSchemaName);
            Assert.AreEqual(defaultSchema, statistics.SchemaName, "The statistics' own name is a declaration's.");
            CollectionAssert.AreEqual(new[] { found + ".t", found + ".u" }, model.Publications.Values.Single().Tables.Select(static table => $"{table.SchemaName}.{table.TableName}").Order(StringComparer.Ordinal).ToArray());
            foreach (var schema in declaredIn)
            {
                Assert.AreEqual(schema == found, model.TextSearchDictionaries[DatabaseModel.CreateTextSearchDictionaryKey(schema, "di")].Options.ContainsKey("accept"));
                Assert.AreEqual(schema == found, model.TextSearchConfigurations[DatabaseModel.CreateTextSearchConfigurationKey(schema, "cf")].Mappings.ContainsKey("word"));
            }
        }
    }

    [TestMethod]
    public void ANameWrittenWithItsSchemaIsLeftAlone()
    {
        var model = Build(
            Objects.Replace("{0}", "public", StringComparison.Ordinal) + Objects.Replace("{0}", "app", StringComparison.Ordinal) + """
                CREATE STATISTICS st ON a, b FROM public.t;
                CREATE PUBLICATION pu FOR TABLE public.t;
                ALTER PUBLICATION pu ADD TABLE public.u;
                ALTER TEXT SEARCH DICTIONARY public.di (accept = false);
                ALTER TEXT SEARCH CONFIGURATION public.cf ADD MAPPING FOR word WITH simple;
                """,
            "app",
            ["app", "public"]);

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.AreEqual("public", model.Statistics.Values.Single().TableSchemaName);
        Assert.IsTrue(model.Publications.Values.Single().Tables.All(static table => table.SchemaName == "public"));
        Assert.IsEmpty(model.TextSearchConfigurations[DatabaseModel.CreateTextSearchConfigurationKey("app", "cf")].Mappings);
        Assert.IsFalse(model.TextSearchDictionaries[DatabaseModel.CreateTextSearchDictionaryKey("app", "di")].Options.ContainsKey("accept"));
    }

    private static DatabaseModel Build(string sql, string defaultSchema, string[] searchPath)
        => new SemanticPipeline().Execute([new PgQueryParser(defaultSchema).Parse(sql) with { FilePath = "/a.sql" }], ["public", "app"], searchPath: searchPath);
}

using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-496: a comment that names its table, or its object, without a schema is about the first the project's <c>searchPath</c> finds, for the kinds that were left in the path's
/// default schema: the comment went nowhere, without a word. PostgreSQL 18 puts each on the same object.
/// </summary>
[TestClass]
public sealed class SearchPathCommentTests
{
    private const string Objects = """
        CREATE FUNCTION {0}.f() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END';
        CREATE TABLE {0}.t (a int CONSTRAINT k CHECK (a > 0), b int);
        CREATE VIEW {0}.v AS SELECT a FROM {0}.t;
        CREATE TRIGGER g BEFORE INSERT ON {0}.t FOR EACH ROW EXECUTE FUNCTION {0}.f();
        CREATE TRIGGER vg INSTEAD OF INSERT ON {0}.v FOR EACH ROW EXECUTE FUNCTION {0}.f();
        CREATE POLICY po ON {0}.t;
        CREATE COLLATION {0}.co (LOCALE = 'C');
        CREATE STATISTICS {0}.st ON a, b FROM {0}.t;
        CREATE TEXT SEARCH DICTIONARY {0}.di (TEMPLATE = simple);
        CREATE TEXT SEARCH CONFIGURATION {0}.cf (PARSER = default);

        """;

    private const string Comments = """
        COMMENT ON CONSTRAINT k ON t IS 'constraint';
        COMMENT ON TRIGGER g ON t IS 'trigger';
        COMMENT ON TRIGGER vg ON v IS 'view trigger';
        COMMENT ON POLICY po ON t IS 'policy';
        COMMENT ON COLLATION co IS 'collation';
        COMMENT ON STATISTICS st IS 'statistics';
        COMMENT ON TEXT SEARCH DICTIONARY di IS 'dictionary';
        COMMENT ON TEXT SEARCH CONFIGURATION cf IS 'configuration';
        """;

    private const string All = "constraint,trigger,view trigger,policy,collation,statistics,dictionary,configuration";

    [TestMethod]
    [DataRow(new[] { "app", "public" }, new[] { "app" }, "app", DisplayName = "in the path's first schema")]
    [DataRow(new[] { "app", "public" }, new[] { "public" }, "public", DisplayName = "in a later one")]
    [DataRow(new[] { "public", "app" }, new[] { "app" }, "app", DisplayName = "in a later one than public")]
    [DataRow(new[] { "app", "public" }, new[] { "public", "app" }, "app", DisplayName = "in both, the first")]
    public void AnUnqualifiedCommentIsAboutTheObjectThePathFinds(string[] searchPath, string[] declaredIn, string commented)
    {
        // As the project loader does with the default searchPath rule, a name without a schema is read as public's or the path's first.
        foreach (var defaultSchema in new[] { "public", searchPath[0] }.Distinct())
        {
            var sql = string.Concat(declaredIn.Select(static schema => Objects.Replace("{0}", schema, StringComparison.Ordinal))) + Comments;
            var model = new SemanticPipeline().Execute([new PgQueryParser(defaultSchema).Parse(sql) with { FilePath = "/a.sql" }], ["public", "app"], searchPath: searchPath);

            Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
            Assert.AreEqual(All, CommentsIn(model, commented));
            foreach (var other in declaredIn.Where(schema => schema != commented))
            {
                Assert.AreEqual(",,,,,,,", CommentsIn(model, other));
            }
        }
    }

    [TestMethod]
    public void ACommentThatWritesItsSchemaIsAboutThatOne()
    {
        var sql = Objects.Replace("{0}", "app", StringComparison.Ordinal) + Objects.Replace("{0}", "public", StringComparison.Ordinal)
            + "COMMENT ON CONSTRAINT k ON public.t IS 'x'; COMMENT ON COLLATION public.co IS 'y';";
        var model = new SemanticPipeline().Execute([new PgQueryParser("app").Parse(sql) with { FilePath = "/a.sql" }], ["public", "app"], searchPath: ["app", "public"]);

        Assert.AreEqual("x,,,,y,,,", CommentsIn(model, "public"));
        Assert.AreEqual(",,,,,,,", CommentsIn(model, "app"));
    }

    private static string CommentsIn(DatabaseModel model, string schema) => string.Join(",",
        model.Constraints[DatabaseModel.CreateConstraintKey(schema, "t", "k")].Comment,
        model.Triggers[DatabaseModel.CreateTriggerKey(schema, "t", "g")].Comment,
        model.Triggers[DatabaseModel.CreateTriggerKey(schema, "v", "vg")].Comment,
        model.Policies[DatabaseModel.CreatePolicyKey(schema, "t", "po")].Comment,
        model.Collations[DatabaseModel.CreateCollationKey(schema, "co")].Comment,
        model.Statistics[DatabaseModel.CreateStatisticsKey(schema, "st")].Comment,
        model.TextSearchDictionaries[DatabaseModel.CreateTextSearchDictionaryKey(schema, "di")].Comment,
        model.TextSearchConfigurations[DatabaseModel.CreateTextSearchConfigurationKey(schema, "cf")].Comment);
}

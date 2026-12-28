using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-499: a collation, a statistics object, an operator, and a text search dictionary or configuration named without a schema in <c>OWNER TO</c> is the first the project's
/// <c>searchPath</c> finds. It was looked for in the path's first schema alone, and the owner ignored with a warning.
/// </summary>
[TestClass]
public sealed class SearchPathOwnerTests
{
    private const string Objects = """
        CREATE TABLE {0}.t (id int PRIMARY KEY, a int, b int);
        CREATE TYPE {0}.mood AS ENUM ('sad', 'ok');
        CREATE COLLATION {0}.co (LOCALE = 'C');
        CREATE STATISTICS {0}.st ON a, b FROM {0}.t;
        CREATE FUNCTION {0}.eq(int, int) RETURNS boolean LANGUAGE sql AS 'SELECT $1 = $2';
        CREATE FUNCTION {0}.eqm({0}.mood, {0}.mood) RETURNS boolean LANGUAGE sql AS 'SELECT $1 = $2';
        CREATE FUNCTION {0}.neg(int) RETURNS int LANGUAGE sql AS 'SELECT -$1';
        CREATE OPERATOR {0}.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = {0}.eq);
        CREATE OPERATOR {0}.=== (LEFTARG = {0}.mood, RIGHTARG = {0}.mood, FUNCTION = {0}.eqm);
        CREATE OPERATOR {0}.~~~ (RIGHTARG = int, FUNCTION = {0}.neg);
        CREATE TEXT SEARCH DICTIONARY {0}.di (TEMPLATE = simple);
        CREATE TEXT SEARCH CONFIGURATION {0}.cf (PARSER = default);

        """;

    private const string Owners = """
        ALTER COLLATION co OWNER TO amy;
        ALTER STATISTICS st OWNER TO amy;
        ALTER OPERATOR === (integer, int4) OWNER TO amy;
        ALTER OPERATOR === (mood, mood) OWNER TO amy;
        ALTER OPERATOR ~~~ (NONE, int) OWNER TO amy;
        ALTER TEXT SEARCH DICTIONARY di OWNER TO amy;
        ALTER TEXT SEARCH CONFIGURATION cf OWNER TO amy;
        """;

    [TestMethod]
    [DataRow(new[] { "app", "public" }, new[] { "app" }, "app", DisplayName = "in the path's first schema")]
    [DataRow(new[] { "app", "public" }, new[] { "public" }, "public", DisplayName = "in a later one")]
    [DataRow(new[] { "public", "app" }, new[] { "app" }, "app", DisplayName = "in a later one than public")]
    [DataRow(new[] { "app", "public" }, new[] { "public", "app" }, "app", DisplayName = "in both, the first")]
    public void AnUnqualifiedOwnerIsSetOnTheObjectThePathFinds(string[] searchPath, string[] declaredIn, string found)
    {
        foreach (var defaultSchema in new[] { "public", searchPath[0] }.Distinct())
        {
            var model = Build(string.Concat(declaredIn.Select(static schema => Objects.Replace("{0}", schema, StringComparison.Ordinal))) + Owners, defaultSchema, searchPath);

            Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
            CollectionAssert.AreEqual(
                new[] { "collation", "operator", "operator", "operator", "statistics", "text search configuration", "text search dictionary" },
                model.Owners.Values.Select(static owner => owner.ObjectKind).Order(StringComparer.Ordinal).ToArray());
            Assert.IsTrue(model.Owners.Values.All(owner => owner.SchemaName == found), string.Join("\n", model.Owners.Keys));
        }
    }

    [TestMethod]
    public void AnOperatorOfTheNameForOtherTypesInAnEarlierSchemaDoesNotHideOne()
    {
        var model = Build(
            """
            CREATE FUNCTION public.eq(int, int) RETURNS boolean LANGUAGE sql AS 'SELECT $1 = $2';
            CREATE FUNCTION app.eq(text, text) RETURNS boolean LANGUAGE sql AS 'SELECT $1 = $2';
            CREATE OPERATOR public.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = public.eq);
            CREATE OPERATOR app.=== (LEFTARG = text, RIGHTARG = text, FUNCTION = app.eq);
            ALTER OPERATOR === (int, int) OWNER TO amy;
            """,
            "app",
            ["app", "public"]);

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.AreEqual("public", model.Owners.Values.Single().SchemaName);
    }

    [TestMethod]
    public void AnOwnerWrittenWithItsSchemaIsLeftAloneAndOneOffThePathIsIgnoredWithAWarning()
    {
        var objects = Objects.Replace("{0}", "app", StringComparison.Ordinal);
        var written = Build(
            objects + Objects.Replace("{0}", "public", StringComparison.Ordinal) + "ALTER COLLATION public.co OWNER TO amy; ALTER OPERATOR public.=== (int, int) OWNER TO amy;",
            "app",
            ["app", "public"]);
        Assert.IsEmpty(written.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.HasCount(2, written.Owners);
        Assert.IsTrue(written.Owners.Values.All(static owner => owner.SchemaName == "public"));

        var offThePath = Build(objects + "ALTER COLLATION co OWNER TO amy; ALTER OPERATOR === (int, int) OWNER TO amy;", "public", ["public"]);
        Assert.IsEmpty(offThePath.Owners);
        Assert.HasCount(2, offThePath.Diagnostics);
    }

    private static DatabaseModel Build(string sql, string defaultSchema, string[] searchPath)
        => new SemanticPipeline().Execute([new PgQueryParser(defaultSchema).Parse(sql) with { FilePath = "/a.sql" }], ["public", "app"], searchPath: searchPath);
}

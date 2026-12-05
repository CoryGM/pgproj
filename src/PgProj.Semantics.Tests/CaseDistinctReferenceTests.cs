using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-394: <c>mood</c> and <c>"Mood"</c> are two types in PostgreSQL. A column of <c>mood</c> whose default names <c>"Mood"</c> lost its reference to
/// <c>public.Mood</c>, because the references of one object were merged without regard to case, so publish could create the column before that type.
/// </summary>
[TestClass]
public sealed class CaseDistinctReferenceTests
{
    private const string Types = "CREATE TYPE mood AS ENUM ('a'); CREATE TYPE \"Mood\" AS ENUM ('a'); ";

    [TestMethod]
    public void AColumnOfOneTypeWhoseDefaultNamesTheOtherDependsOnBoth()
    {
        var model = Build(Types + "CREATE TABLE t (m mood DEFAULT 'a'::\"Mood\"::text::mood);");

        var column = model.Tables["public.t"].Columns.Single();
        CollectionAssert.Contains(model.Tables["public.t"].ReferencedTypes.ToList(), "public.Mood", "the table's own references");

        CollectionAssert.Contains(column.ReferencedTypes.ToList(), "public.Mood");
        CollectionAssert.Contains(column.ReferencedTypes.ToList(), "public.mood");
    }

    [TestMethod]
    public void AViewThatCastsToOneTypeAndTheOtherDependsOnBoth()
    {
        var model = Build(Types + "CREATE TABLE t (x text); CREATE VIEW v AS SELECT x::mood AS a, x::\"Mood\" AS b FROM t;");

        var view = model.Views["public.v"];

        CollectionAssert.Contains(view.ReferencedTypes.ToList(), "public.Mood");
        CollectionAssert.Contains(view.ReferencedTypes.ToList(), "public.mood");
    }

    [TestMethod]
    public void AViewThatCallsOneFunctionAndTheOtherDependsOnBoth()
    {
        var model = Build("""
            CREATE FUNCTION f() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;
            CREATE FUNCTION "F"() RETURNS int LANGUAGE sql AS $$ SELECT 2 $$;
            CREATE VIEW v AS SELECT f() AS a, "F"() AS b;
            """);

        var view = model.Views["public.v"];

        Assert.AreEqual(2, view.ReferencedFunctions.Count, string.Join(", ", view.ReferencedFunctions));
    }

    [TestMethod]
    public void ACommentOnAColumnIsKeptOnThatColumnWhenAnotherDiffersOnlyInCase()
    {
        var model = Build("CREATE TABLE t (a int, \"A\" int); COMMENT ON COLUMN t.\"A\" IS 'upper';");

        var table = model.Tables["public.t"];

        Assert.IsNull(table.Columns.Single(static column => column.Name == "a").Comment);
        Assert.AreEqual("upper", table.Columns.Single(static column => column.Name == "A").Comment);
    }

    [TestMethod]
    public void AnIndexExpressionOverOneColumnDoesNotNameTheOneThatDiffersOnlyInCase()
    {
        var model = Build("CREATE TABLE t (a int, \"A\" int); CREATE INDEX ix ON t ((a + 1));");

        var index = model.Indexes.Values.Single();

        Assert.IsTrue(index.ReferencedColumns.Any(static column => column.EndsWith(".a", StringComparison.Ordinal)), string.Join(", ", index.ReferencedColumns));
        Assert.IsFalse(index.ReferencedColumns.Any(static column => column.EndsWith(".A", StringComparison.Ordinal)), string.Join(", ", index.ReferencedColumns));
    }

    [TestMethod]
    public void ATableTakesItsColumnsFromTheParentThatIsDoneNotFromOneThatDiffersOnlyInCase()
    {
        var model = Build("""
            CREATE TABLE base (x int);
            CREATE TABLE g () INHERITS (base);
            CREATE TABLE c () INHERITS ("G");
            CREATE TABLE "G" () INHERITS (base);
            """);

        CollectionAssert.AreEqual(new[] { "x" }, model.Tables["public.c"].Columns.Select(static column => column.Name).ToList());
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

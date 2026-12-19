using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-458: a column marked <c>-- @renamed-from: a</c> in a table that still has a column <c>a</c> is not renamed (diff and publish add it and keep <c>a</c>), and
/// <c>build</c> says so at the column, once, rather than leaving the annotation set aside without a word.
/// </summary>
[TestClass]
public sealed class RenameOfAKeptColumnWarningTests
{
    [TestMethod]
    public void AnAnnotationNamingAKeptColumnIsAWarningAtTheColumn()
    {
        var warnings = Warnings("CREATE TABLE public.t (\n    id int PRIMARY KEY,\n    a int,\n    -- @renamed-from: a\n    b int\n);");

        var warning = warnings.Single();
        StringAssert.Contains(warning.Message, "public.t.b is marked -- @renamed-from: a, but the table still has a column a, so it is not renamed: diff and publish add b and keep a.");
        Assert.AreEqual("/project/sql/t.sql", warning.Location?.FilePath);
        Assert.AreEqual(5, warning.Location?.Line, "At the column.");
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY,\n    -- @renamed-from: a\n    b int);")]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int, b int);")]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY,\n    -- @renamed-from: b\n    b int);")]
    public void ARealRenameOrNoAnnotationIsNoWarning(string sql)
    {
        Assert.IsEmpty(Warnings(sql));
    }

    [TestMethod]
    public void APartitionedTablesColumnIsWarnedAboutOnce()
    {
        var warnings = Warnings("""
            CREATE TABLE public.p (
                id int,
                a int,
                -- @renamed-from: a
                b int
            ) PARTITION BY RANGE (id);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);
            CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (10) TO (20);
            """);

        Assert.HasCount(1, warnings);
    }

    private static SemanticDiagnostic[] Warnings(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = "/project/sql/t.sql" }]).Diagnostics
            .Where(static diagnostic => diagnostic.Message.Contains("@renamed-from", StringComparison.Ordinal))
            .ToArray();
}

using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-376: keys trimmed names and joined them with dots, so a table renamed from <c>"t "</c> to <c>t</c> was no change, and <c>"a.b".c</c> was the same
/// object as <c>a."b.c"</c>. A name with a dot or a double quote in it, or a space at either end, is now quoted in a key; every other name keeps its key.
/// </summary>
[TestClass]
public sealed class OddNameDiffTests
{
    private const string OddNames = """
        CREATE SCHEMA "a.b";
        CREATE SCHEMA a;
        CREATE TABLE "a.b".c (id int CONSTRAINT "c.pk" PRIMARY KEY, " note" text);
        CREATE TABLE a."b.c" (id int PRIMARY KEY, c_id int CONSTRAINT "fk.c" REFERENCES "a.b".c (id));
        CREATE TABLE public." t" (x int);
        CREATE INDEX "i.x" ON "a.b".c (" note");
        CREATE VIEW a."v.w" AS SELECT id FROM a."b.c";
        CREATE SEQUENCE a."seq.n" OWNED BY a."b.c".id;
        """;

    [TestMethod]
    public void ATableRenamedFromANameWithATrailingSpaceIsADropAndACreate()
    {
        var changes = new DiffEngine().Diff(Build("CREATE TABLE \"t \" (x int);"), Build("CREATE TABLE t (x int);"));

        Assert.AreEqual("public.\"t \"", changes.Removed.Single(static change => change.NodeKind == ChangeNodeKind.Table).NodeId);
        Assert.AreEqual("public.t", changes.Added.Single(static change => change.NodeKind == ChangeNodeKind.Table).NodeId);
        Assert.AreEqual(0, changes.Modified.Count);
    }

    [TestMethod]
    public void ANameWithALeadingSpaceIsNotTheNameWithout()
    {
        var changes = new DiffEngine().Diff(Build("CREATE TABLE \" t\" (x int);"), Build("CREATE TABLE t (x int);"));

        Assert.AreEqual("public.\" t\"", changes.Removed.Single(static change => change.NodeKind == ChangeNodeKind.Table).NodeId);
        Assert.AreEqual("public.t", changes.Added.Single(static change => change.NodeKind == ChangeNodeKind.Table).NodeId);
    }

    [TestMethod]
    public void ProjectsOfOddNamesAgainstThemselvesAreNoChange()
    {
        var changes = new DiffEngine().Diff(Build(OddNames), Build(OddNames));

        Assert.AreEqual(0, changes.Added.Count + changes.Removed.Count + changes.Modified.Count,
            string.Join(", ", changes.Added.Select(static change => "+" + change.NodeId).Concat(changes.Removed.Select(static change => "-" + change.NodeId)).Concat(changes.Modified.Select(static change => "~" + change.NodeId))));
    }

    [TestMethod]
    public void ProjectsOfOddNamesWrittenAnotherWayAreNoChange()
    {
        // The same objects with other spacing and with the schemas written where they were left to the default.
        var other = OddNames
            .Replace("CREATE TABLE public.\" t\"", "CREATE TABLE   \" t\"", StringComparison.Ordinal)
            .Replace("(id int PRIMARY KEY, c_id", "( id int PRIMARY KEY ,  c_id", StringComparison.Ordinal);

        var changes = new DiffEngine().Diff(Build(OddNames), Build(other));

        Assert.AreEqual(0, changes.Added.Count + changes.Removed.Count + changes.Modified.Count);
    }

    [TestMethod]
    public void AChangeToAnObjectWithADotInItsNameIsThatObjectsChange()
    {
        var changes = new DiffEngine().Diff(Build(OddNames), Build(OddNames.Replace("\" note\" text", "\" note\" varchar(20)", StringComparison.Ordinal)));

        Assert.AreEqual("\"a.b\".c", changes.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Table).NodeId);
        Assert.AreEqual(0, changes.Added.Count + changes.Removed.Count);
    }

    [TestMethod]
    public void TwoTablesWhoseNamesJoinToTheSameTextAreTwoChanges()
    {
        var changes = new DiffEngine().Diff(
            Build("CREATE SCHEMA \"a.b\"; CREATE SCHEMA a;"),
            Build("CREATE SCHEMA \"a.b\"; CREATE SCHEMA a; CREATE TABLE \"a.b\".c (x int); CREATE TABLE a.\"b.c\" (y int);"));

        CollectionAssert.AreEquivalent(
            new[] { "\"a.b\".c", "a.\"b.c\"" },
            changes.Added.Where(static change => change.NodeKind == ChangeNodeKind.Table).Select(static change => change.NodeId).ToArray());
    }

    [TestMethod]
    public void OrdinaryNamesKeepTheirNodeIds()
    {
        var changes = new DiffEngine().Diff(Build(string.Empty), Build("""
            CREATE SCHEMA "Sales";
            CREATE TABLE "Sales"."Orders" ("Id" int CONSTRAINT "Orders_pk" PRIMARY KEY, "order" int, "my col" text);
            CREATE TABLE public."order" (x int);
            CREATE INDEX "Orders_order_idx" ON "Sales"."Orders" ("order");
            """));

        CollectionAssert.IsSubsetOf(
            new[] { "Sales.Orders", "Sales.Orders.Orders_pk", "public.order", "Sales.Orders_order_idx" },
            changes.Added.Select(static change => change.NodeId).ToArray(),
            string.Join(", ", changes.Added.Select(static change => change.NodeId)));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

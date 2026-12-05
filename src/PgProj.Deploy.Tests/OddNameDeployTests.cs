using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-376: a name with a dot or a double quote in it, or a space at either end, is quoted in a key, and the script names such an object by its own names:
/// a key is split back into them at the dots outside quotes. Every other name is written as before.
/// </summary>
[TestClass]
public sealed class OddNameDeployTests
{
    private const string OddNames = """
        CREATE SCHEMA "a.b";
        CREATE SCHEMA a;
        CREATE TABLE "a.b".c (id int CONSTRAINT "c.pk" PRIMARY KEY, " note" text);
        CREATE TABLE a."b.c" (id int PRIMARY KEY, c_id int CONSTRAINT "fk.c" REFERENCES "a.b".c (id), qty int CONSTRAINT "qty.positive" CHECK (qty > 0));
        CREATE INDEX "i.x" ON "a.b".c (" note");
        CREATE SEQUENCE a."seq.n" OWNED BY a."b.c".qty;
        COMMENT ON CONSTRAINT "qty.positive" ON a."b.c" IS 'positive';
        """;

    [TestMethod]
    public void AProjectOfOddNamesIsCreatedUnderItsOwnNames()
    {
        var script = Script(string.Empty, OddNames);

        StringAssert.Contains(script, "CREATE TABLE \"a.b\".\"c\"");
        StringAssert.Contains(script, "CREATE TABLE \"a\".\"b.c\"");
        StringAssert.Contains(script, "REFERENCES \"a.b\".\"c\"");
        StringAssert.Contains(script, "ON \"a.b\".\"c\"");
        StringAssert.Contains(script, "ALTER SEQUENCE \"a\".\"seq.n\" OWNED BY \"a\".\"b.c\".\"qty\";");
        StringAssert.Contains(script, "COMMENT ON CONSTRAINT \"qty.positive\" ON \"a\".\"b.c\"");
        Assert.DoesNotContain("\"a\".\"b\".\"c\"", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AChildInheritsFromAParentWithADotInItsSchemaName()
    {
        const string Tables = "CREATE SCHEMA \"a.b\"; CREATE TABLE \"a.b\".c (id int); CREATE TABLE public.child (id int);";

        var added = Script(Tables, "CREATE SCHEMA \"a.b\"; CREATE TABLE \"a.b\".c (id int); CREATE TABLE public.child (id int) INHERITS (\"a.b\".c);");
        var removed = Script("CREATE SCHEMA \"a.b\"; CREATE TABLE \"a.b\".c (id int); CREATE TABLE public.child (id int) INHERITS (\"a.b\".c);", Tables);

        StringAssert.Contains(added, "ALTER TABLE \"public\".\"child\" INHERIT \"a.b\".\"c\";");
        StringAssert.Contains(removed, "ALTER TABLE \"public\".\"child\" NO INHERIT \"a.b\".\"c\";");
    }

    [TestMethod]
    public void ATableRenamedFromANameWithATrailingSpaceIsDroppedAndCreatedAndThatIsDestructive()
    {
        var batch = Batch(Build("CREATE TABLE \"t \" (x int);"), Build("CREATE TABLE t (x int);"));
        var script = new ScriptGenerator().GenerateSqlScript(batch);

        StringAssert.Contains(script, "DROP TABLE \"public\".\"t \"");
        StringAssert.Contains(script, "CREATE TABLE \"public\".\"t\"");
        Assert.IsTrue(batch.GetDestructiveOperations().Any(static operation => operation.Operation.NodeId == "public.\"t \""),
            string.Join(", ", batch.GetDestructiveOperations().Select(static operation => operation.Operation.NodeId)));
    }

    [TestMethod]
    public void OddNamesAgainstThemselvesMakeNoScript()
    {
        var batch = Batch(Build(OddNames), Build(OddNames));

        Assert.AreEqual(0, batch.Operations.Count, new ScriptGenerator().GenerateSqlScript(batch));
    }

    private static string Script(string oldSql, string newSql)
        => new ScriptGenerator().GenerateSqlScript(Batch(Build(oldSql), Build(newSql)));

    private static OperationBatch Batch(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

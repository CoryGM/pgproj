using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-495: a partition created with its own columns and attached is created with the CHECK constraints its parent has by then, without which PostgreSQL refuses the attach
/// (<c>42804</c>, <c>child table is missing constraint</c>). One the parent gets after the attach is left to PostgreSQL, which adds it to the partition.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AttachedPartitionParentCheckTests
{
    private const string Parent = "CREATE TABLE public.p (a int, c int CONSTRAINT k CHECK (c > 0)) PARTITION BY LIST (a);\n";
    private const string Reordered = "CREATE TABLE public.q (c int CONSTRAINT k CHECK (c > 0), a int);\nALTER TABLE public.p ATTACH PARTITION public.q FOR VALUES IN (3);\n";

    [TestMethod]
    [DataRow(Parent, Parent + Reordered, "CONSTRAINT \"k\" CHECK (c > 0)", DisplayName = "the database's")]
    [DataRow(Parent + "ALTER TABLE public.p ADD CONSTRAINT later CHECK (c < 9);", Parent + "ALTER TABLE public.p ADD CONSTRAINT later CHECK (c < 9);" + Reordered, "CONSTRAINT \"k\" CHECK (c > 0)|CONSTRAINT \"later\" CHECK (c < 9)", DisplayName = "one the partition does not state")]
    [DataRow("CREATE TABLE public.p (a int, c int, CONSTRAINT k CHECK (p.c > 0)) PARTITION BY LIST (a);", "CREATE TABLE public.p (a int, c int, CONSTRAINT k CHECK (p.c > 0)) PARTITION BY LIST (a);" + Reordered, "CONSTRAINT \"k\" CHECK (c > 0)", DisplayName = "written with the parent's name")]
    [DataRow(Parent + "ALTER TABLE public.p ADD CONSTRAINT gone CHECK (c < 9);", Parent + Reordered, "CONSTRAINT \"k\" CHECK (c > 0)", DisplayName = "not one this publish drops")]
    [DataRow("CREATE TABLE public.p (a int, c int CONSTRAINT k CHECK (c > 0) NOT ENFORCED) PARTITION BY LIST (a);", "CREATE TABLE public.p (a int, c int CONSTRAINT k CHECK (c > 0) NOT ENFORCED) PARTITION BY LIST (a);" + Reordered, "CONSTRAINT \"k\" CHECK (c > 0) NOT ENFORCED", DisplayName = "not enforced")]
    [DataRow("CREATE TABLE public.g (a int, c int CONSTRAINT k CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE public.p PARTITION OF public.g FOR VALUES IN (3) PARTITION BY LIST (a);", "CREATE TABLE public.g (a int, c int CONSTRAINT k CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE public.p PARTITION OF public.g FOR VALUES IN (3) PARTITION BY LIST (a);" + Reordered, "CONSTRAINT \"k\" CHECK (c > 0)", DisplayName = "a grandparent's")]
    [DataRow("CREATE TABLE public.z (a int);", "CREATE TABLE public.z (a int);" + Parent + "CREATE TABLE public.b (LIKE public.p INCLUDING ALL);" + Reordered, "CONSTRAINT \"k\" CHECK (c > 0)", DisplayName = "one created before it")]
    [DataRow("CREATE TABLE public.z (a int);", "CREATE TABLE public.z (a int);" + Parent + Reordered, "", DisplayName = "not one created after it")]
    public void ThePartitionIsCreatedWithTheChecksItsParentHasByThen(string live, string project, string checks)
    {
        var partition = Operations(live, project).OfType<CreateOperation>().Single(static operation => operation.NodeId == "public.q");
        var sql = partition.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.AreEqual(checks, string.Join("|", sql.Split('\n').Where(static line => line.Contains("CHECK", StringComparison.Ordinal)).Select(static line => line.Trim().TrimEnd(','))));
        Assert.IsLessThan(sql.IndexOf("ATTACH PARTITION", StringComparison.Ordinal), sql.IndexOf("\n)", StringComparison.Ordinal));
    }

    [TestMethod]
    public void AChangedCheckIsWrittenAsTheParentHasItAtThatPoint()
    {
        const string Changed = "CREATE TABLE public.p (a int, c int CONSTRAINT k CHECK (c > 5)) PARTITION BY LIST (a);\n";
        var operations = Operations(Parent, Changed + Reordered.Replace("c > 0", "c > 5", StringComparison.Ordinal));

        var partition = operations.FindIndex(static operation => operation is CreateOperation { NodeId: "public.q" });
        var created = operations.FindIndex(static operation => operation is CreateOperation { NodeId: "public.p.k" });
        Assert.IsGreaterThanOrEqualTo(0, created);
        var sql = operations[partition].GenerateSql();
        Assert.DoesNotContain("c > 0", sql, "the old one is dropped by then");
        Assert.AreEqual(created < partition, sql.Contains("CHECK (c > 5)", StringComparison.Ordinal));
    }

    [TestMethod]
    public void APartitionInItsParentsColumnOrderIsLeftAsItWas()
    {
        var partition = Operations(Parent, Parent + "CREATE TABLE public.q (a int, c int CONSTRAINT k CHECK (c > 0));\nALTER TABLE public.p ATTACH PARTITION public.q FOR VALUES IN (3);")
            .OfType<CreateOperation>().Single(static operation => operation.NodeId == "public.q");

        Assert.IsEmpty(partition.ParentChecks);
        StringAssert.Contains(partition.GenerateSql(), "CREATE TABLE \"public\".\"q\" PARTITION OF \"public\".\"p\" FOR VALUES IN (3);");
    }

    private static List<SqlOperation> Operations(string live, string project)
    {
        var from = Build(live);
        var to = Build(project);
        return [.. new ScriptGenerator().Generate(new DiffEngine().Diff(from, to), new DependencyAnalyzer().Analyze(from, to)).Operations];
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

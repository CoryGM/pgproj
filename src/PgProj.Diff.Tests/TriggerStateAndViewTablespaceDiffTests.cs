using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: found by mutation testing. A trigger the project states as enabled is the same as one the database has with no state; the firing modes of a trigger's
/// copies on partitions are reported each with its partition, the database's own state shown as it is; and a materialized view's tablespace is a change on its own.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TriggerStateAndViewTablespaceDiffTests
{
    private const string Tables = """
        CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TABLE public.parted (a int) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.parted FOR VALUES FROM (1) TO (10);
        CREATE TABLE public.p2 PARTITION OF public.parted FOR VALUES FROM (10) TO (20);
        CREATE TRIGGER tr AFTER INSERT ON public.parted FOR EACH ROW EXECUTE FUNCTION public.f();

        """;

    [TestMethod]
    public void ATriggerTheProjectStatesAsEnabledIsTheSameAsOneWithNoState()
    {
        Assert.IsTrue(IsEmpty(Diff(Build(Tables), Build(Tables + "ALTER TABLE public.parted ENABLE TRIGGER tr;"))));
    }

    [TestMethod]
    public void APartitionsStateIsShownWithItsPartitionAndTheDatabasesStateAsItIs()
    {
        var detail = SingleDetail(
            Build(Tables + "ALTER TABLE public.p1 DISABLE TRIGGER tr;"),
            Build(Tables + "ALTER TABLE public.p1 ENABLE ALWAYS TRIGGER tr; ALTER TABLE public.p2 ENABLE REPLICA TRIGGER tr;"));

        Assert.AreEqual(nameof(TriggerDefinition.PartitionStates), detail.PropertyName);
        Assert.AreEqual("public.p1: DISABLE; public.p2: ENABLE", detail.OldValue?.ToString());
        Assert.AreEqual("public.p1: ENABLE ALWAYS; public.p2: ENABLE REPLICA", detail.NewValue?.ToString());
    }

    [TestMethod]
    [DataRow("\"public\".f()", DisplayName = "public, quoted")]
    [DataRow("\"pg_catalog\".f()", DisplayName = "pg_catalog, quoted")]
    public void ATriggerFunctionInADefaultSchemaWrittenQuotedIsTheSameFunction(string function)
    {
        var quoted = Build(Tables.Replace("EXECUTE FUNCTION public.f()", "EXECUTE FUNCTION " + function, StringComparison.Ordinal));

        Assert.IsTrue(IsEmpty(Diff(Build(Tables.Replace("EXECUTE FUNCTION public.f()", "EXECUTE FUNCTION f()", StringComparison.Ordinal)), quoted)));
    }

    [TestMethod]
    public void AMaterializedViewsTablespaceAloneIsAChange()
    {
        var detail = SingleDetail(
            Build("CREATE MATERIALIZED VIEW public.mv TABLESPACE ts1 AS SELECT 1 AS a;"),
            Build("CREATE MATERIALIZED VIEW public.mv TABLESPACE ts2 AS SELECT 1 AS a;"));

        Assert.AreEqual(nameof(ViewDefinition.TablespaceName), detail.PropertyName);
        Assert.AreEqual("ts1", detail.OldValue?.ToString());
        Assert.AreEqual("ts2", detail.NewValue?.ToString());
    }

    private static ModificationDetail SingleDetail(DatabaseModel live, DatabaseModel project)
    {
        var changes = Diff(live, project);
        Assert.IsEmpty(changes.Added);
        Assert.IsEmpty(changes.Removed);
        var details = changes.Modified.Single().Details;
        Assert.HasCount(1, details, string.Join(", ", details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}")));
        return details[0];
    }

    private static ChangeSet Diff(DatabaseModel live, DatabaseModel project) => new DiffEngine().Diff(live, project);

    private static bool IsEmpty(ChangeSet changes) => changes.Added.Count == 0 && changes.Removed.Count == 0 && changes.Modified.Count == 0;

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

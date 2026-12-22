using static PgProj.Deploy.Tests.GeneratorScenario;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-467: a partition's <c>NOT NULL ... NOT VALID</c> (PostgreSQL 18) was left out of the script, and of the database's model, in both forms of partition, so
/// <c>diff</c> never converged (attached) or never saw it (<c>PARTITION OF</c>).
/// </summary>
[TestClass]
public sealed class PartitionNotValidNotNullDeployTests
{
    private const string Parent = "CREATE TABLE public.p (id int, k int) PARTITION BY RANGE (k); ";

    [TestMethod]
    public void AnAttachedPartitionsNotValidNotNullIsAddedAfterItIsAttached()
    {
        var script = Script(
            string.Empty,
            Parent + "CREATE TABLE public.a2 (id int, k int); ALTER TABLE public.p ATTACH PARTITION public.a2 FOR VALUES FROM (0) TO (10); "
            + "ALTER TABLE public.a2 ADD CONSTRAINT a2_nn NOT NULL id NOT VALID;");

        var attach = script.IndexOf("ATTACH PARTITION", StringComparison.Ordinal);
        var add = script.IndexOf("ALTER TABLE \"public\".\"a2\" ADD CONSTRAINT \"a2_nn\" NOT NULL \"id\" NOT VALID;", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, add, script);
        Assert.IsGreaterThan(attach, add, script);
    }

    [TestMethod]
    public void APartitionOfTablesNotValidNotNullOnItsParentsColumnIsAddedAfterIt()
    {
        var script = Script(
            string.Empty,
            Parent + "CREATE TABLE public.a2 PARTITION OF public.p FOR VALUES FROM (0) TO (10); ALTER TABLE public.a2 ADD CONSTRAINT a2_nn NOT NULL id NOT VALID;");

        var create = script.IndexOf("PARTITION OF", StringComparison.Ordinal);
        var add = script.IndexOf("ALTER TABLE \"public\".\"a2\" ADD CONSTRAINT \"a2_nn\" NOT NULL \"id\" NOT VALID;", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, add, script);
        Assert.IsGreaterThan(create, add, script);
    }
}

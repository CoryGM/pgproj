using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-400: an aggregate's revoked default (<c>REVOKE ... ON FUNCTION app.ag(int) FROM PUBLIC</c>, since an aggregate is a function to <c>REVOKE</c>) is compared as a
/// routine's is (G-338): one only the project has is added, one only the database has is removed (<c>PUBLIC</c> gets its privilege back), the same written
/// another way is no change, and one on an aggregate the project drops goes with it. Before G-400 the database's was not read, so the project's was added on every run.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AggregateRevokeDiffTests
{
    private const string Objects = "CREATE SCHEMA app; CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int); ";
    private const string Revoke = "REVOKE ALL ON FUNCTION app.ag(int) FROM PUBLIC;";

    [TestMethod]
    [DataRow("REVOKE EXECUTE ON FUNCTION app.ag(integer) FROM PUBLIC;", "REVOKE ALL ON FUNCTION app.ag(int4) FROM public;")]
    [DataRow("", "GRANT EXECUTE ON FUNCTION app.ag(int) TO PUBLIC;")]
    public void TheSameWrittenDifferentlyIsNoChange(string one, string other)
    {
        Assert.AreEqual(0, GrantChanges(Build(Objects + one), Build(Objects + other)));
        Assert.AreEqual(0, GrantChanges(Build(Objects + other), Build(Objects + one)));
        Assert.AreEqual(0, GrantChanges(Build(Objects + Revoke), Build(Objects + Revoke)));
    }

    [TestMethod]
    public void OneOnlyTheProjectHasIsAddedAndOneOnlyTheDatabaseHasIsRemoved()
    {
        var added = new DiffEngine().Diff(Build(Objects), Build(Objects + Revoke));
        Assert.IsTrue(((GrantDefinition)added.Added.Single(static change => change.Node is GrantDefinition).Node).RevokesDefault);
        Assert.AreEqual(1, GrantChanges(added));

        var removed = new DiffEngine().Diff(Build(Objects + Revoke), Build(Objects));
        Assert.IsTrue(((GrantDefinition)removed.Removed.Single(static change => change.NodeKind == ChangeNodeKind.Grant).Node!).RevokesDefault);
        Assert.AreEqual(1, GrantChanges(removed), "The database's revoke the project does not state is removed, as a routine's is: the default is given back.");
    }

    [TestMethod]
    public void ARevokeOnAnAggregateOfAnotherArgumentListIsADifferentChange()
    {
        const string other = "CREATE AGGREGATE app.ag(bigint) (SFUNC = int8pl, STYPE = bigint); ";
        var live = Build(Objects + other + Revoke);
        var project = Build(Objects + other + "REVOKE ALL ON FUNCTION app.ag(bigint) FROM PUBLIC;");

        Assert.AreEqual(2, GrantChanges(live, project), "One removed (int), one added (bigint).");
    }

    [TestMethod]
    public void ARevokeOnAnAggregateTheProjectDropsGoesWithIt()
    {
        var changes = new DiffEngine().Diff(Build(Objects + Revoke), Build("CREATE SCHEMA app;"));

        Assert.AreEqual(0, changes.Removed.Count(static change => change.NodeKind == ChangeNodeKind.Grant));
    }

    private static int GrantChanges(DatabaseModel live, DatabaseModel project) => GrantChanges(new DiffEngine().Diff(live, project));

    private static int GrantChanges(ChangeSet result)
        => result.Added.Count(static change => change.Node is GrantDefinition) + result.Removed.Count(static change => change.NodeKind == ChangeNodeKind.Grant);

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

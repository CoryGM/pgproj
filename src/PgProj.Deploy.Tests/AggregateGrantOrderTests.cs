namespace PgProj.Deploy.Tests;

/// <summary>
/// G-369: a grant or revoke on an aggregate (<c>ON FUNCTION app.ag(int)</c>, since an aggregate is a function to <c>GRANT</c>) is tied to the aggregate, as one on a
/// function is to the function: it comes after <c>CREATE AGGREGATE</c>, and when the aggregate is dropped and created again its grants and revokes are written
/// again, so a <c>REVOKE ... FROM PUBLIC</c> is not lost. <c>ALL FUNCTIONS IN SCHEMA</c>, which covers aggregates too, comes after them.
/// </summary>
[TestClass]
public sealed class AggregateGrantOrderTests
{
    private const string Base = "CREATE SCHEMA app; ";
    private const string Aggregate = "CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int);";
    private const string Changed = "CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int, INITCOND = '0');";
    private const string Grants = " REVOKE ALL ON FUNCTION app.ag(int) FROM PUBLIC; GRANT EXECUTE ON FUNCTION app.ag(int) TO app_reader;";

    [TestMethod]
    public void TheGrantsComeAfterTheAggregate()
    {
        // The grants declared first, the aggregate after them.
        DependencyOrderAssert.CreatedBefore(Base, Grants + " " + Aggregate, "CREATE AGGREGATE", "REVOKE ");
        DependencyOrderAssert.CreatedBefore(Base, Grants + " " + Aggregate, "CREATE AGGREGATE", "GRANT ");
    }

    [TestMethod]
    public void ARecreatedAggregateGetsItsGrantsAndRevokesBack()
    {
        var statements = DependencyOrderAssert.Statements(DependencyOrderAssert.Build(Base + Aggregate + Grants), DependencyOrderAssert.Build(Base + Changed + Grants));
        var listing = string.Join("\n---\n", statements);

        var drop = statements.FindIndex(static statement => statement.StartsWith("DROP AGGREGATE", StringComparison.Ordinal));
        var create = statements.FindIndex(static statement => statement.StartsWith("CREATE AGGREGATE", StringComparison.Ordinal));
        var revoke = statements.FindIndex(static statement => statement.StartsWith("REVOKE ", StringComparison.Ordinal) && statement.Contains("PUBLIC", StringComparison.OrdinalIgnoreCase));
        var grant = statements.FindIndex(static statement => statement.StartsWith("GRANT ", StringComparison.Ordinal) && statement.Contains("app_reader", StringComparison.Ordinal));
        Assert.IsTrue(drop >= 0 && create > drop, listing);
        Assert.IsGreaterThan(create, revoke, listing);
        Assert.IsGreaterThan(create, grant, listing);
    }

    [TestMethod]
    public void AGrantOnAllFunctionsInTheSchemaComesAfterTheAggregate()
    {
        // PostgreSQL's ALL FUNCTIONS IN SCHEMA covers aggregates, so the grant depends on them as on the schema's functions.
        var model = DependencyOrderAssert.Build(Base + "GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA app TO app_reader; " + Aggregate);
        var graph = new PgProj.Dependencies.DependencyAnalyzer().Analyze(model);
        var grant = graph.Nodes.Values.Single(static node => node.SemanticNode is PgProj.Semantics.GrantDefinition);

        var dependencies = graph.GetDependencies(grant.NodeId).Select(static node => node.NodeId).ToList();
        CollectionAssert.Contains(dependencies, "app.ag(int4)", string.Join(", ", dependencies));
    }

    [TestMethod]
    public void AGrantOnAnotherOverloadIsNotTiedToTheAggregate()
    {
        var model = DependencyOrderAssert.Build(Base + Aggregate + " CREATE AGGREGATE app.ag(bigint) (SFUNC = int8pl, STYPE = bigint); GRANT EXECUTE ON FUNCTION app.ag(bigint) TO app_reader;");
        var graph = new PgProj.Dependencies.DependencyAnalyzer().Analyze(model);
        var grant = graph.Nodes.Values.Single(static node => node.SemanticNode is PgProj.Semantics.GrantDefinition);

        var dependencies = graph.GetDependencies(grant.NodeId).Select(static node => node.NodeId).ToList();
        CollectionAssert.Contains(dependencies, "app.ag(int8)", string.Join(", ", dependencies));
        CollectionAssert.DoesNotContain(dependencies, "app.ag(int4)", string.Join(", ", dependencies));
    }

    [TestMethod]
    public void RevokingPublicsDefaultOnANewAggregateTakesNothingAway()
    {
        // As on a new function: the aggregate did not exist, so nothing anyone could run is taken away.
        var batch = DependencyOrderAssert.Generate(DependencyOrderAssert.Build(Base), DependencyOrderAssert.Build(Base + Grants + " " + Aggregate));

        Assert.IsEmpty(batch.GetDestructiveOperations(), string.Join("\n", batch.GetDestructiveOperations().SelectMany(static operation => operation.Reasons)));
    }

    [TestMethod]
    public void RevokingPublicsDefaultOnARecreatedAggregateTakesNothingAway()
    {
        var batch = DependencyOrderAssert.Generate(DependencyOrderAssert.Build(Base + Aggregate + Grants), DependencyOrderAssert.Build(Base + Changed + Grants));

        Assert.IsEmpty(batch.GetDestructiveOperations(), string.Join("\n", batch.GetDestructiveOperations().SelectMany(static operation => operation.Reasons)));
    }

    [TestMethod]
    public void RevokingPublicsDefaultOnAnAggregateThatExistsIsARevoke()
    {
        var batch = DependencyOrderAssert.Generate(DependencyOrderAssert.Build(Base + Aggregate), DependencyOrderAssert.Build(Base + Aggregate + Grants));

        Assert.IsTrue(batch.GetDestructiveOperations().Any(static operation => operation.Reasons.Any(static reason => reason.Contains("FROM PUBLIC", StringComparison.Ordinal))));
    }

    [TestMethod]
    public void AnAggregateWhoseRevokeTheDatabaseHasAndTheProjectStatesNeedsNothing()
    {
        // G-400: the database's revoke is read back, so the project's is not a change. Before, it was written on every publish, and was destructive.
        var statements = DependencyOrderAssert.Statements(DependencyOrderAssert.Build(Base + Aggregate + Grants), DependencyOrderAssert.Build(Base + Aggregate + Grants));
        Assert.IsEmpty(statements, string.Join("\n---\n", statements));
    }

    [TestMethod]
    public void GivingAnAggregatesDefaultBackIsAGrantToPublicAndTakesNothingAway()
    {
        // The database has the revoke, the project does not state it: as for a routine, PUBLIC gets EXECUTE back (publish warns), which takes nothing away.
        var batch = DependencyOrderAssert.Generate(DependencyOrderAssert.Build(Base + Aggregate + " REVOKE ALL ON FUNCTION app.ag(int) FROM PUBLIC;"), DependencyOrderAssert.Build(Base + Aggregate));
        var statements = batch.Operations.Select(static operation => operation.GenerateSql().Trim()).ToList();

        CollectionAssert.AreEqual(new[] { "GRANT ALL PRIVILEGES ON FUNCTION \"app\".\"ag\"(pg_catalog.int4) TO PUBLIC;" }, statements);
        Assert.IsEmpty(batch.GetDestructiveOperations());
    }

    [TestMethod]
    public void ARecreatedAggregateOfAProjectThatLeavesGrantsOutGetsTheDatabasesPrivilegesBack()
    {
        // G-400: with excludeGrants the privileges the database had on a routine come back when it is dropped and created again; an aggregate is a routine here.
        var live = DependencyOrderAssert.Build(Base + Aggregate);
        live.UnmodeledPrivileges =
        [
            new PgProj.Semantics.UnmodeledPrivilege("function", "app", "ag", "GRANT EXECUTE ON FUNCTION app.ag(integer) TO app_reader"),
            new PgProj.Semantics.UnmodeledPrivilege("function", "app", "other", "GRANT EXECUTE ON FUNCTION app.other(integer) TO app_reader"),
        ];

        var statements = DependencyOrderAssert.Statements(live, DependencyOrderAssert.Build(Base + Changed));

        var create = statements.FindIndex(static statement => statement.StartsWith("CREATE AGGREGATE", StringComparison.Ordinal));
        var restored = statements.FindIndex(static statement => statement.EndsWith("GRANT EXECUTE ON FUNCTION app.ag(integer) TO app_reader;", StringComparison.Ordinal));
        Assert.IsTrue(create >= 0 && restored > create, string.Join("\n---\n", statements));
        Assert.IsFalse(statements.Any(static statement => statement.Contains("app.other", StringComparison.Ordinal)), "Only the aggregate's own name.");
    }
}

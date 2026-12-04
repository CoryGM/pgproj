using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-367: PostgreSQL drops a view's triggers and rules, and a materialized view's indexes and extended statistics, with the view. A view that publish drops and
/// creates again (around a change to a column it reads, G-103, or because its own columns change, G-104) has each of them the project keeps dropped first and
/// created again after it, with its comment.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RebuiltViewDependentsDeployTests
{
    private const string Function = "CREATE FUNCTION s.ins() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; ";

    private const string OnView = "CREATE TRIGGER vt INSTEAD OF INSERT ON s.v FOR EACH ROW EXECUTE FUNCTION s.ins(); COMMENT ON TRIGGER vt ON s.v IS 'writes'; "
        + "CREATE RULE vr AS ON DELETE TO s.v DO INSTEAD NOTHING; ";

    private const string OnMaterializedView = "CREATE UNIQUE INDEX mi ON s.m (id); COMMENT ON INDEX s.mi IS 'the key'; "
        + "CREATE STATISTICS s.mst ON id, n FROM s.m; COMMENT ON STATISTICS s.mst IS 'stats'; ";

    private static readonly LiveDependency ViewReadsN = new("view", "s.v", "s.t", "n");

    [TestMethod]
    public void AViewRebuiltAroundAColumnChangeGetsItsTriggersAndRulesBack()
    {
        var script = Script(
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); " + Function + "CREATE VIEW s.v AS SELECT t.id, t.n FROM s.t t; " + OnView,
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n bigint); " + Function + "CREATE VIEW s.v AS SELECT t.id, t.n FROM s.t t; " + OnView,
            ViewReadsN);

        AssertInOrder(script, "DROP TRIGGER \"vt\" ON \"s\".\"v\"", "DROP VIEW \"s\".\"v\"", "TYPE bigint", "CREATE OR REPLACE VIEW \"s\".\"v\"", "CREATE TRIGGER vt ", "COMMENT ON TRIGGER \"vt\" ON \"s\".\"v\" IS 'writes'");
        AssertInOrder(script, "DROP RULE \"vr\" ON \"s\".\"v\"", "DROP VIEW \"s\".\"v\"", "CREATE OR REPLACE VIEW \"s\".\"v\"", "CREATE RULE vr ");
    }

    [TestMethod]
    public void AViewReplacedInPlaceKeepsItsTriggersAndRules()
    {
        var script = Script(
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); " + Function + "CREATE VIEW s.v AS SELECT t.id FROM s.t t; " + OnView,
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); " + Function + "CREATE VIEW s.v AS SELECT t.id, t.n FROM s.t t; " + OnView,
            ViewReadsN);

        Assert.DoesNotContain("TRIGGER", script, StringComparison.Ordinal);
        Assert.DoesNotContain("RULE", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AMaterializedViewRebuiltAroundAColumnChangeGetsItsIndexesAndStatisticsBack()
    {
        var script = Script(
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); CREATE MATERIALIZED VIEW s.m AS SELECT t.id, t.n FROM s.t t; " + OnMaterializedView,
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n bigint); CREATE MATERIALIZED VIEW s.m AS SELECT t.id, t.n FROM s.t t; " + OnMaterializedView,
            new LiveDependency("materialized view", "s.m", "s.t", "n"));

        AssertInOrder(script, "DROP INDEX \"s\".\"mi\"", "DROP MATERIALIZED VIEW \"s\".\"m\"", "TYPE bigint", "CREATE MATERIALIZED VIEW \"s\".\"m\"", "CREATE UNIQUE INDEX \"mi\"", "COMMENT ON INDEX \"s\".\"mi\" IS 'the key'");
        AssertInOrder(script, "DROP STATISTICS \"s\".\"mst\"", "DROP MATERIALIZED VIEW \"s\".\"m\"", "CREATE MATERIALIZED VIEW \"s\".\"m\"", "CREATE STATISTICS \"s\".\"mst\"", "COMMENT ON STATISTICS \"s\".\"mst\" IS 'stats'");
    }

    [TestMethod]
    public void AChangedMaterializedViewGetsItsStatisticsBack()
    {
        var script = Script(
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); CREATE MATERIALIZED VIEW s.m AS SELECT t.id, t.n FROM s.t t; " + OnMaterializedView,
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); CREATE MATERIALIZED VIEW s.m AS SELECT t.id, t.n, 1 AS one FROM s.t t; " + OnMaterializedView);

        AssertInOrder(script, "DROP STATISTICS \"s\".\"mst\"", "DROP MATERIALIZED VIEW \"s\".\"m\"", "CREATE MATERIALIZED VIEW \"s\".\"m\"", "CREATE STATISTICS \"s\".\"mst\"", "COMMENT ON STATISTICS \"s\".\"mst\" IS 'stats'");
        Assert.AreEqual(1, CountOf(script, "CREATE UNIQUE INDEX \"mi\""), script);
    }

    [TestMethod]
    public void AMaterializedViewAlteredInPlaceKeepsItsIndexesAndStatistics()
    {
        var script = Script(
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); CREATE MATERIALIZED VIEW s.m AS SELECT t.id, t.n FROM s.t t; " + OnMaterializedView,
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); CREATE MATERIALIZED VIEW s.m WITH (fillfactor = 70) AS SELECT t.id, t.n FROM s.t t; " + OnMaterializedView);

        StringAssert.Contains(script, "SET (fillfactor");
        Assert.DoesNotContain("INDEX", script, StringComparison.Ordinal);
        Assert.DoesNotContain("STATISTICS", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ATriggerChangedWithTheViewIsCreatedOnce()
    {
        var changedOnView = OnView.Replace("'writes'", "'writes too'", StringComparison.Ordinal).Replace("INSTEAD OF INSERT", "INSTEAD OF INSERT OR UPDATE", StringComparison.Ordinal);
        var script = Script(
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n int); " + Function + "CREATE VIEW s.v AS SELECT t.id, t.n FROM s.t t; " + OnView,
            "CREATE SCHEMA s; CREATE TABLE s.t (id int, n bigint); " + Function + "CREATE VIEW s.v AS SELECT t.id, t.n FROM s.t t; " + changedOnView,
            ViewReadsN);

        Assert.AreEqual(1, CountOf(script, "CREATE TRIGGER vt "), script);
        AssertInOrder(script, "DROP VIEW \"s\".\"v\"", "CREATE OR REPLACE VIEW \"s\".\"v\"", "CREATE TRIGGER vt ", "INSERT OR UPDATE");
    }

    private static string Script(string oldSql, string newSql, LiveDependency? live = null)
    {
        var oldModel = Build(oldSql);
        if (live is not null)
        {
            // What the server records: the view reads the column the table alter retypes (G-103).
            oldModel.LiveDependencies = [live];
        }

        var newModel = Build(newSql);
        var generator = new ScriptGenerator();
        var batch = generator.Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
        Assert.AreEqual(0, batch.GetUnsupportedOperations().Count(), generator.GenerateSqlScript(batch));
        return generator.GenerateSqlScript(batch);
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static void AssertInOrder(string script, params string[] fragments)
    {
        var position = -1;
        foreach (var fragment in fragments)
        {
            var found = script.IndexOf(fragment, position + 1, StringComparison.Ordinal);
            Assert.IsGreaterThan(position, found, $"Expected '{fragment}' after position {position} in:\n{script}");
            position = found;
        }
    }

    private static int CountOf(string text, string fragment)
    {
        var count = 0;
        for (var index = text.IndexOf(fragment, StringComparison.Ordinal); index >= 0; index = text.IndexOf(fragment, index + 1, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}

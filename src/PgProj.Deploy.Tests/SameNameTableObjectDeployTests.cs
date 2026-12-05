using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-374: a constraint, a trigger and a policy of one table may share a name. Each is created, changed and dropped on its own, and the script names a
/// trigger or a policy as it always has (<c>schema.table.name</c>), without the kind its key now carries.
/// </summary>
[TestClass]
public sealed class SameNameTableObjectDeployTests
{
    private const string Table = "CREATE TABLE public.t (x int CONSTRAINT chk CHECK (x > 0)); ";

    private const string Function = "CREATE FUNCTION public.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; ";

    private const string Trigger = "CREATE TRIGGER chk BEFORE UPDATE ON public.t FOR EACH ROW WHEN (NEW.x > 0) EXECUTE FUNCTION public.trg(); ";

    private const string Policy = "ALTER TABLE public.t ENABLE ROW LEVEL SECURITY; CREATE POLICY chk ON public.t USING (x > 0); ";

    private const string All = Table + Function + Trigger + Policy;

    [TestMethod]
    public void AllThreeAreCreated()
    {
        var script = Script(string.Empty, All);

        StringAssert.Contains(script, "ADD CONSTRAINT \"chk\"\nCHECK (x > 0)");
        StringAssert.Contains(script, "CREATE TRIGGER chk ");
        StringAssert.Contains(script, "CREATE POLICY \"chk\"");
    }

    [TestMethod]
    public void TheProjectAgainstItselfIsNoChange()
    {
        var changes = new DiffEngine().Diff(Build(All), Build(All));

        Assert.AreEqual(0, changes.Added.Count + changes.Removed.Count + changes.Modified.Count);
    }

    [TestMethod]
    public void ChangingTheTriggerChangesOnlyTheTrigger()
    {
        var changes = new DiffEngine().Diff(Build(All), Build(All.Replace("BEFORE UPDATE ON", "BEFORE INSERT OR UPDATE ON", StringComparison.Ordinal)));

        Assert.AreEqual(0, changes.Added.Count + changes.Removed.Count);
        Assert.AreEqual(ChangeNodeKind.Trigger, changes.Modified.Single().NodeKind);
    }

    [TestMethod]
    public void RemovingThePolicyDropsOnlyThePolicy()
    {
        var script = Script(All, Table + Function + Trigger + "ALTER TABLE public.t ENABLE ROW LEVEL SECURITY; ");

        StringAssert.Contains(script, "DROP POLICY \"chk\" ON \"public\".\"t\"");
        Assert.DoesNotContain("DROP TRIGGER", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP CONSTRAINT", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ATriggerAndAPolicyRebuiltAroundAColumnChangeAreNamedAsBefore()
    {
        var live = Build(All);
        live.LiveDependencies =
        [
            new LiveDependency("policy", DatabaseModel.CreatePolicyKey("public", "t", "chk"), "public.t", "x"),
            new LiveDependency("trigger", DatabaseModel.CreateTriggerKey("public", "t", "chk"), "public.t", "x"),
        ];

        var script = Script(live, Build(All.Replace("x int", "x bigint", StringComparison.Ordinal)));

        StringAssert.Contains(script, "-- public.t.chk is dropped here and recreated below");
        StringAssert.Contains(script, "DROP POLICY \"chk\" ON \"public\".\"t\"");
        StringAssert.Contains(script, "DROP TRIGGER \"chk\" ON \"public\".\"t\"");
        StringAssert.Contains(script, "CREATE POLICY \"chk\"");
        StringAssert.Contains(script, "CREATE TRIGGER chk ");
        Assert.DoesNotContain("trigger:", script, StringComparison.Ordinal);
        Assert.DoesNotContain("policy:", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ATriggerThatCannotBeRecreatedIsNamedAsBefore()
    {
        var live = Build(All);
        live.LiveDependencies = [new LiveDependency("trigger", DatabaseModel.CreateTriggerKey("public", "t", "other"), "public.t", "x")];

        var batch = Batch(live, Build(All.Replace("x int", "x bigint", StringComparison.Ordinal)));

        var blocked = batch.Operations.OfType<BlockedOperation>().Single();
        StringAssert.Contains(blocked.Message, "The trigger public.t.other must be dropped and recreated");
    }

    private static string Script(string oldSql, string newSql) => Script(Build(oldSql), Build(newSql));

    private static string Script(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().GenerateSqlScript(Batch(oldModel, newModel));

    private static OperationBatch Batch(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

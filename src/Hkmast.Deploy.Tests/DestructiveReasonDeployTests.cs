// G-459 (package P5)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// What <see cref="OperationBatch.GetDestructiveOperations"/> reports, and why, as <c>publish --execute</c> names it when it refuses without
/// <c>--allow-destructive</c>: a revoke on a type or routine the database has, even one dropped and created again, takes access away, one on an object the script
/// creates does not; and each reason names what is lost.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DestructiveReasonDeployTests
{
    private const string Schema = "CREATE SCHEMA app; ";

    [TestMethod]
    [DataRow(
        "CREATE FUNCTION app.f() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$; ",
        "CREATE FUNCTION app.f() RETURNS bigint LANGUAGE sql AS $$ SELECT 1 $$; REVOKE ALL ON FUNCTION app.f() FROM PUBLIC;",
        "DROP FUNCTION",
        DisplayName = "a function whose return type changes")]
    [DataRow(
        "CREATE PROCEDURE app.p(a integer) LANGUAGE sql AS $$ SELECT 1 $$; ",
        "CREATE PROCEDURE app.p(b integer) LANGUAGE sql AS $$ SELECT 1 $$; REVOKE ALL ON PROCEDURE app.p(integer) FROM PUBLIC;",
        "DROP PROCEDURE",
        DisplayName = "a procedure whose argument is renamed")]
    [DataRow(
        "CREATE AGGREGATE app.total(integer) (SFUNC = int4pl, STYPE = integer); ",
        "CREATE AGGREGATE app.total(integer) (SFUNC = int4pl, STYPE = integer, INITCOND = '0'); REVOKE ALL ON FUNCTION app.total(integer) FROM PUBLIC;",
        "DROP AGGREGATE",
        DisplayName = "an aggregate whose initial value changes")]
    [DataRow(
        "CREATE TYPE app.span AS RANGE (SUBTYPE = integer); ",
        "CREATE TYPE app.span AS RANGE (SUBTYPE = bigint); REVOKE ALL ON TYPE app.span FROM PUBLIC;",
        "DROP TYPE",
        DisplayName = "a range type whose subtype changes")]
    public void TakingTheDefaultFromAnObjectDroppedAndCreatedAgainIsDestructive(string live, string project, string drop)
    {
        var statements = Statements(Build(Schema + live), Build(Schema + project), out var batch);

        Assert.IsTrue(statements.Any(statement => statement.StartsWith(drop, StringComparison.Ordinal)), string.Join("\n", statements));
        var destructive = batch.GetDestructiveOperations().Single(static destructive => destructive.Operation.NodeKind == ChangeNodeKind.Grant);
        StringAssert.StartsWith(destructive.Reasons.Single(), "grant revoked: REVOKE ALL PRIVILEGES ON ");
    }

    [TestMethod]
    public void TakingTheDefaultFromANewProcedureTakesNothingAway()
    {
        Statements(Build(Schema), Build(Schema + "CREATE PROCEDURE app.p(a integer) LANGUAGE sql AS $$ SELECT 1 $$; REVOKE ALL ON PROCEDURE app.p(integer) FROM PUBLIC;"), out var batch);

        Assert.IsEmpty(batch.GetDestructiveOperations());
    }

    [TestMethod]
    public void EachEnumLabelRemovedIsNamed()
    {
        const string Use = " CREATE TABLE public.m (id int, cur public.mood);";
        Statements(Build($"CREATE TYPE public.mood AS ENUM ('sad', 'ok', 'meh', 'happy');{Use}"), Build($"CREATE TYPE public.mood AS ENUM ('sad', 'happy');{Use}"), out var two);
        Statements(Build($"CREATE TYPE public.mood AS ENUM ('sad', 'ok', 'happy');{Use}"), Build($"CREATE TYPE public.mood AS ENUM ('sad', 'happy');{Use}"), out var one);

        Assert.AreEqual(
            "enum labels 'ok', 'meh' removed while columns use the type; a row holding one stops the publish",
            two.GetDestructiveOperations().Single().Reasons.Single());
        Assert.AreEqual(
            "enum label 'ok' removed while columns use the type; a row holding one stops the publish",
            one.GetDestructiveOperations().Single().Reasons.Single());
    }

    [TestMethod]
    public void ADroppedMaterializedViewOrExtensionSaysWhatIsLost()
    {
        Statements(Build("CREATE TABLE public.t (id int); CREATE MATERIALIZED VIEW public.mv AS SELECT id FROM public.t;"), Build("CREATE TABLE public.t (id int);"), out var view);
        Statements(Build("CREATE EXTENSION hstore;"), Build(string.Empty), out var extension);

        Assert.AreEqual("materialized view dropped; its computed data is lost until it is refreshed", view.GetDestructiveOperations().Single().Reasons.Single());
        Assert.AreEqual("extension dropped; every object it owns is dropped with it", extension.GetDestructiveOperations().Single().Reasons.Single());
    }

    [TestMethod]
    public void ADroppedServerOrMappingNamesWhatStopsWorking()
    {
        const string Wrapper = "CREATE FOREIGN DATA WRAPPER w; ";
        Statements(Build(Wrapper + "CREATE SERVER remote FOREIGN DATA WRAPPER w; CREATE USER MAPPING FOR app_user SERVER remote;"), Build(Wrapper), out var batch);

        CollectionAssert.AreEquivalent(
            new[]
            {
                "user mapping dropped; app_user no longer connects through remote with it",
                "foreign server dropped; every foreign table and connection through remote stops working",
            },
            batch.GetDestructiveOperations().SelectMany(static destructive => destructive.Reasons).ToArray());
    }

    [TestMethod]
    public void AnEventTriggerWithoutItsEventIsStillNamedAsDropped()
    {
        var batch = new OperationBatch
        {
            Operations = [new DropOperation { NodeId = "e", NodeKind = ChangeNodeKind.EventTrigger, Node = new EventTriggerDefinition("e", "e") }],
        };

        Assert.AreEqual("event trigger dropped; it no longer runs on its event", batch.GetDestructiveOperations().Single().Reasons.Single());
    }

    [TestMethod]
    public void ABlankDeploymentScriptIsRefused()
    {
        var batch = new OperationBatch { Operations = [] };

        Assert.ThrowsExactly<ArgumentException>(() => batch.MergePreDeploymentScript(" "));
        Assert.ThrowsExactly<ArgumentException>(() => batch.MergePostDeploymentScript(" "));
    }

    private static List<string> Statements(DatabaseModel oldModel, DatabaseModel newModel, out OperationBatch batch)
    {
        batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
        return batch.Operations
            .Where(static operation => operation is not SchemaCreateOperation)
            .Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal).Trim())
            .ToList();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

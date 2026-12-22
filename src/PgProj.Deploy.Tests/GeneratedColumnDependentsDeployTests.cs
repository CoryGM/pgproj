// G-459 (package P3)
using PgProj.Semantics;
using static PgProj.Deploy.Tests.GeneratorScenario;

namespace PgProj.Deploy.Tests;

/// <summary>
/// What a table alter does to what uses a generated column (G-430, G-433, G-439): a virtual column made ordinary, or one whose expression changes, is dropped and
/// added again, and what is on it is rebuilt around that; a stored one made ordinary keeps its place (<c>DROP EXPRESSION</c>), and so does what is on it. A live
/// object the database records as a generated column, or as a kind pgproj does not know, is refused, even when its key names an object the project has.
/// </summary>
[TestClass]
public sealed class GeneratedColumnDependentsDeployTests
{
    [TestMethod]
    public void AnOrdinaryColumnMadeGeneratedLeavesItsIndexAlone()
    {
        var statements = Statements("CREATE TABLE public.t (id int, g int); CREATE INDEX t_g ON public.t (g);",
            "CREATE TABLE public.t (id int, g int GENERATED ALWAYS AS (id * 2) STORED); CREATE INDEX t_g ON public.t (g);");

        Assert.HasCount(1, statements, Show(statements));
        Assert.StartsWith("-- TODO: Column \"g\" of \"public\".\"t\" became a generated column.", statements[0]);
    }

    [TestMethod]
    public void AStoredColumnMadeOrdinaryKeepsItsPlaceAndItsIndex()
    {
        CollectionAssert.AreEqual(
            new[] { "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;" },
            Statements("CREATE TABLE public.t (id int, g int GENERATED ALWAYS AS (id * 2) STORED); CREATE INDEX t_g ON public.t (g);",
                "CREATE TABLE public.t (id int, g int); CREATE INDEX t_g ON public.t (g);").ToArray());
    }

    [TestMethod]
    public void AVirtualColumnMadeOrdinaryHasItsCheckRebuiltAroundIt()
    {
        var batch = Batch("CREATE TABLE public.t (id int, v int GENERATED ALWAYS AS (id * 2) VIRTUAL, CONSTRAINT v_pos CHECK (v > 0));",
            "CREATE TABLE public.t (id int, v int, CONSTRAINT v_pos CHECK (v > 0));");
        var statements = Statements(batch);

        Assert.AreEqual("ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"v_pos\";", statements[0], Show(statements));
        Assert.AreEqual(
            "public.t.v_pos is dropped here and recreated below: it uses column public.t.v, which is dropped and added again, and PostgreSQL drops it with the column.",
            batch.Operations[0].Reason);
        Assert.AreEqual("ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"v_pos\";", statements[^1], Show(statements));
    }

    [TestMethod]
    public void AVirtualColumnLeftAsItIsKeepsItsCheck()
    {
        CollectionAssert.AreEqual(
            new[] { "ALTER TABLE \"public\".\"t\" ADD COLUMN \"n\" int;" },
            Statements("CREATE TABLE public.t (id int, v int GENERATED ALWAYS AS (id * 2) VIRTUAL, CONSTRAINT v_pos CHECK (v > 0));",
                "CREATE TABLE public.t (id int, v int GENERATED ALWAYS AS (id * 2) VIRTUAL, n int, CONSTRAINT v_pos CHECK (v > 0));").ToArray());
    }

    [TestMethod]
    public void AGeneratedColumnInTheWayIsRefused_ThoughACheckOfTheTableHasItsName()
    {
        // The generated column's key is public.t.g, as is the key of the CHECK named g: the refusal is for the column, not a rebuild of the CHECK.
        const string Sql = "CREATE TABLE public.t (n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT g CHECK (n > 0));";

        var batch = Batch(Live(Sql, new LiveDependency("generated column", "public.t.g", "public.t", "n")), Build(Sql.Replace("(n int,", "(n bigint,", StringComparison.Ordinal)));

        var refusal = batch.Operations.OfType<BlockedOperation>().Single();
        Assert.StartsWith("The generated column public.t.g is in the way because it uses column public.t.n", refusal.Message);
    }

    [TestMethod]
    public void ADependentOfAKindPgprojDoesNotKnowIsRefused_ThoughItsKeyNamesAViewOfTheProject()
    {
        const string Sql = "CREATE TABLE public.t (id int, n int); CREATE VIEW public.v AS SELECT id FROM public.t;";

        var batch = Batch(Live(Sql, new LiveDependency("other", "public.v", "public.t", "n")), Build(Sql.Replace("n int)", "n bigint)", StringComparison.Ordinal)));

        Assert.HasCount(1, Refusals(batch));
        Assert.IsFalse(Statements(batch).Any(static statement => statement.StartsWith("DROP VIEW", StringComparison.Ordinal)), Show(Statements(batch)));
    }
}

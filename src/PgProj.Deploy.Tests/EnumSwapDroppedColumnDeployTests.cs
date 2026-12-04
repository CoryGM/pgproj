using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-393: an enum type rebuilt under its columns (G-191) took every column of the database's table that used it, also one the same publish drops, and moved it
/// onto the rebuilt type first, so a row holding the removed label stopped the publish although the column was going away. Such a column is now dropped by the
/// rebuild, before the old type is (which PostgreSQL will not drop while a column uses it), and not moved; the table's alter leaves it. A column the project
/// renames is still moved, under its database name.
/// </summary>
[TestClass]
public sealed class EnumSwapDroppedColumnDeployTests
{
    private const string OldTypes = "CREATE TYPE public.mood AS ENUM ('happy', 'sad');";

    private const string NewTypes = "CREATE TYPE public.mood AS ENUM ('happy');";

    [TestMethod]
    public void AColumnTheSamePublishDropsIsDroppedBeforeTheOldTypeAndNotMoved()
    {
        var batch = Generate(
            Build(OldTypes + " CREATE TABLE public.t (id int, keep public.mood, gone public.mood DEFAULT 'sad', also_gone public.mood[], note text DEFAULT 'sad'::public.mood);"),
            Build(NewTypes + " CREATE TABLE public.t (id int, keep public.mood);"));

        Assert.IsEmpty(batch.GetUnsupportedOperations());
        var script = new ScriptGenerator().GenerateSqlScript(batch).ReplaceLineEndings("\n");
        var swap = batch.Operations.OfType<EnumSwapOperation>().Single().GenerateSql().ReplaceLineEndings("\n");
        foreach (var column in new[] { "gone", "also_gone", "note" })
        {
            Assert.DoesNotContain($"ALTER COLUMN \"{column}\" TYPE", script);
            Assert.DoesNotContain($"ALTER COLUMN \"{column}\" DROP DEFAULT", script);
            Assert.AreEqual(1, CountOf(script, $"DROP COLUMN \"{column}\""), script);
            Assert.IsLessThan(swap.IndexOf("DROP TYPE \"public\".\"mood_pgproj_old\";", StringComparison.Ordinal), swap.IndexOf($"ALTER TABLE \"public\".\"t\" DROP COLUMN \"{column}\";", StringComparison.Ordinal), swap);
        }

        StringAssert.Contains(swap, "ALTER COLUMN \"keep\" TYPE \"public\".\"mood\" USING \"keep\"::text::\"public\".\"mood\";", swap);
    }

    [TestMethod]
    public void DroppingAColumnOfTheRebuiltEnumStillNeedsConsent()
    {
        // A reorder needs no consent of its own, so what is left to consent to is the column dropped.
        var batch = Generate(
            Build("CREATE TYPE public.mood AS ENUM ('happy', 'sad'); CREATE TABLE public.t (id int, keep public.mood, gone public.mood);"),
            Build("CREATE TYPE public.mood AS ENUM ('sad', 'happy'); CREATE TABLE public.t (id int, keep public.mood);"));

        var reasons = batch.GetDestructiveOperations().SelectMany(static operation => operation.Reasons).ToArray();
        Assert.IsTrue(reasons.Any(static reason => reason.Contains("gone", StringComparison.Ordinal)), string.Join("; ", reasons));
    }

    [TestMethod]
    public void AColumnTheProjectRenamesIsMovedUnderItsDatabaseName()
    {
        var batch = Generate(
            Build(OldTypes + " CREATE TABLE public.t (id int, old_name public.mood DEFAULT 'happy');"),
            Build(NewTypes + " CREATE TABLE public.t (id int,\n-- @renamed-from: old_name\nnew_name public.mood DEFAULT 'happy');"));

        Assert.IsEmpty(batch.GetUnsupportedOperations());
        var script = new ScriptGenerator().GenerateSqlScript(batch).ReplaceLineEndings("\n");
        StringAssert.Contains(script, "ALTER COLUMN \"old_name\" TYPE \"public\".\"mood\" USING \"old_name\"::text::\"public\".\"mood\";", script);
        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"old_name\" SET DEFAULT 'happy';", script);
        StringAssert.Contains(script, "RENAME COLUMN \"old_name\" TO \"new_name\";", script);
        Assert.DoesNotContain("DROP COLUMN", script);
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static OperationBatch Generate(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

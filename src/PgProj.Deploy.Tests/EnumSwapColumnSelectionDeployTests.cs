using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// Which columns a type's rebuild (G-191, G-119) takes. G-392: the columns were those whose types included the rebuilt one, and a column's types include
/// those its default names, so a <c>text</c> column with <c>DEFAULT 'happy'::mood</c> was moved onto the rebuilt enum. Only a column of the type, or an
/// array of it, is moved now; a column whose default is all that names the type keeps its type, and its default is dropped and set again around the
/// rebuild, so the old type can be dropped.
/// </summary>
[TestClass]
public sealed class EnumSwapColumnSelectionDeployTests
{
    [TestMethod]
    public void AColumnWhoseDefaultOnlyNamesTheEnumKeepsItsTypeAndItsDefaultIsSetAgain()
    {
        const string Table = " CREATE TABLE public.t (id int, c text DEFAULT 'happy'::public.mood, m public.mood, ms public.mood[]);";
        var batch = Generate(Build($"CREATE TYPE public.mood AS ENUM ('happy', 'sad', 'meh');{Table}"), Build($"CREATE TYPE public.mood AS ENUM ('happy', 'sad');{Table}"));

        Assert.IsEmpty(batch.GetUnsupportedOperations());
        var script = new ScriptGenerator().GenerateSqlScript(batch);
        var swap = batch.Operations.OfType<EnumSwapOperation>().Single();
        var sql = swap.GenerateSql().ReplaceLineEndings("\n");
        Assert.IsFalse(script.Contains("ALTER COLUMN \"c\" TYPE", StringComparison.Ordinal), script);
        StringAssert.Contains(sql, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" DROP DEFAULT;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" SET DEFAULT 'happy'::public.mood;", sql);
        StringAssert.Contains(sql, "ALTER COLUMN \"m\" TYPE \"public\".\"mood\" USING \"m\"::text::\"public\".\"mood\";", sql);
        StringAssert.Contains(sql, "ALTER COLUMN \"ms\" TYPE \"public\".\"mood\"[] USING \"ms\"::text[]::\"public\".\"mood\"[];", sql);
        Assert.IsLessThan(sql.IndexOf("DROP TYPE \"public\".\"mood_pgproj_old\";", StringComparison.Ordinal), sql.IndexOf("ALTER COLUMN \"c\" SET DEFAULT", StringComparison.Ordinal), sql);
    }

    [TestMethod]
    public void AnEnumOnlyADefaultNamesIsStillRebuiltAndTheDefaultMovedToTheNewType()
    {
        const string Table = " CREATE TABLE public.u (id int, note text NOT NULL DEFAULT 'sad'::public.mood);";
        var batch = Generate(Build($"CREATE TYPE public.mood AS ENUM ('happy', 'sad', 'meh');{Table}"), Build($"CREATE TYPE public.mood AS ENUM ('happy', 'sad');{Table}"));

        Assert.IsEmpty(batch.GetUnsupportedOperations());
        var sql = string.Join("\n", batch.Operations.Select(static operation => operation.GenerateSql())).ReplaceLineEndings("\n");
        var rename = sql.IndexOf("ALTER TYPE \"public\".\"mood\" RENAME TO \"mood_pgproj_old\";", StringComparison.Ordinal);
        var create = sql.IndexOf("CREATE TYPE \"public\".\"mood\"", StringComparison.Ordinal);
        var drop = sql.IndexOf("ALTER COLUMN \"note\" DROP DEFAULT;", StringComparison.Ordinal);
        var set = sql.IndexOf("ALTER COLUMN \"note\" SET DEFAULT 'sad'::public.mood;", StringComparison.Ordinal);
        var dropOld = sql.IndexOf("DROP TYPE \"public\".\"mood_pgproj_old\";", StringComparison.Ordinal);
        Assert.IsTrue(rename >= 0 && create > rename && drop > create && set > drop && dropOld > set, sql);
        Assert.DoesNotContain("ALTER COLUMN \"note\" TYPE", sql);
    }

    [TestMethod]
    public void AViewOnAColumnWhoseDefaultOnlyNamesTheEnumIsNotInTheWay()
    {
        // The rebuild changes c's default only, so neither a view nor a partial index on c is dropped for it.
        const string Table = " CREATE TABLE public.t (id int, c text DEFAULT 'happy'::public.mood, m public.mood); CREATE INDEX t_c ON public.t (id) WHERE c <> 'x';";
        var batch = Generate(Build($"CREATE TYPE public.mood AS ENUM ('happy', 'sad', 'meh');{Table}"), Build($"CREATE TYPE public.mood AS ENUM ('happy', 'sad');{Table}"));

        var script = new ScriptGenerator().GenerateSqlScript(batch);
        Assert.DoesNotContain("t_c", script);
    }

    [TestMethod]
    public void ACompositeColumnWhoseDefaultOnlyNamesTheTypeKeepsItsTypeInTheRebuild()
    {
        const string Table = " CREATE TABLE public.t (id int, a public.addr, s text DEFAULT (ROW('x', 'y')::public.addr)::text);";
        var batch = Generate(
            Build($"CREATE TYPE public.addr AS (street text, zip varchar(5));{Table}"),
            Build($"CREATE TYPE public.addr AS (street text, zip varchar(10));{Table}"));

        Assert.IsEmpty(batch.GetUnsupportedOperations());
        var sql = batch.Operations.OfType<CompositeSwapOperation>().Single().GenerateSql().ReplaceLineEndings("\n");
        StringAssert.Contains(sql, "ALTER COLUMN \"a\" TYPE \"public\".\"addr\" USING", sql);
        Assert.DoesNotContain("ALTER COLUMN \"s\" TYPE", sql);
        StringAssert.Contains(sql, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"s\" DROP DEFAULT;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"s\" SET DEFAULT (ROW('x', 'y')::public.addr)::text;", sql);
    }

    [TestMethod]
    public void ACompositeTypeOnlyADefaultNamesIsRebuiltSoTheDefaultIsWrittenForTheNewType()
    {
        // ALTER ATTRIBUTE in place would leave the default holding the old field's type (ROW('x', 'y'::varchar(5))), which the project no longer says.
        const string Table = " CREATE TABLE public.t (id int, s text DEFAULT (ROW('x', 'y')::public.addr)::text);";
        var batch = Generate(
            Build($"CREATE TYPE public.addr AS (street text, zip varchar(5));{Table}"),
            Build($"CREATE TYPE public.addr AS (street text, zip varchar(10));{Table}"));

        Assert.IsEmpty(batch.GetUnsupportedOperations());
        var sql = batch.Operations.OfType<CompositeSwapOperation>().Single().GenerateSql().ReplaceLineEndings("\n");
        Assert.DoesNotContain("ALTER COLUMN \"s\" TYPE", sql);
        Assert.DoesNotContain("_pgproj_move", sql);
        StringAssert.Contains(sql, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"s\" DROP DEFAULT;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"s\" SET DEFAULT (ROW('x', 'y')::public.addr)::text;\nDROP TYPE \"public\".\"addr_pgproj_old\";", sql);
    }

    private static OperationBatch Generate(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

// G-459 (package P6)
using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// Which columns a type's rebuild under its columns takes (G-191, G-119), and what it leaves: the users that refuse it, named in order; a table the publish
/// drops; a child table and a partition; a column whose default is all that names the type; a column the project replaces rather than renames; and the checks
/// and indexes dropped around the rebuild, and those left alone.
/// </summary>
[TestClass]
public sealed class TypeSwapColumnsDeployTests
{
    private const string OldTypes = "CREATE TYPE public.mood AS ENUM ('happy', 'sad'); ";

    private const string NewTypes = "CREATE TYPE public.mood AS ENUM ('happy'); ";

    [TestMethod]
    [DataRow(1, "public.d1 uses it")]
    [DataRow(2, "public.d1, public.d2 use it")]
    [DataRow(5, "public.d1, public.d2, public.d3, public.d4, public.d5 use it")]
    [DataRow(7, "public.d1, public.d2, public.d3, public.d4, public.d5 and 2 more use it")]
    public void AnEnumOtherObjectsUseIsRefusedNamingTheFirstFiveInOrder(int domains, string users)
    {
        // Declared last to first, so the order named is the refusal's own.
        var declared = string.Concat(Enumerable.Range(1, domains).Reverse().Select(static number => $"CREATE DOMAIN public.d{number} AS public.mood; "));

        var batch = Generate(OldTypes + declared + "CREATE TABLE public.t (c public.mood);", NewTypes + declared + "CREATE TABLE public.t (c public.mood);");

        StringAssert.Contains(
            batch.GetUnsupportedOperations().OfType<BlockedOperation>().Single().Message,
            $"it cannot here: {users}, and pgproj rebuilds an enum type only under table columns, not under a domain, a composite type, or a routine.");
    }

    [TestMethod]
    public void TheColumnsAreMovedTableByTableInTheOrderOfTheirNames()
    {
        var script = Script(
            OldTypes + "CREATE TABLE public.b (c public.mood); CREATE TABLE public.a (c public.mood);",
            NewTypes + "CREATE TABLE public.b (c public.mood); CREATE TABLE public.a (c public.mood);");

        Assert.IsLessThan(
            script.IndexOf("ALTER TABLE \"public\".\"b\" ALTER COLUMN \"c\" TYPE", StringComparison.Ordinal),
            script.IndexOf("ALTER TABLE \"public\".\"a\" ALTER COLUMN \"c\" TYPE", StringComparison.Ordinal),
            script);
    }

    [TestMethod]
    public void ATableThePublishDropsIsNotMoved()
    {
        var script = Script(OldTypes + "CREATE TABLE public.t (c public.mood); CREATE TABLE public.u (c public.mood);", NewTypes + "CREATE TABLE public.t (c public.mood);");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE \"public\".\"mood\" USING \"c\"::text::\"public\".\"mood\";", script);
        Assert.DoesNotContain("ALTER TABLE \"public\".\"u\" ALTER COLUMN", script);
        Assert.IsLessThan(script.IndexOf("ALTER TYPE \"public\".\"mood\" RENAME", StringComparison.Ordinal), script.IndexOf("DROP TABLE \"public\".\"u\";", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AChildTableWhoseDefaultAloneNamesTheEnumDoesNotRefuseTheRebuild()
    {
        const string tables = "CREATE TABLE public.p (id int); CREATE TABLE public.k (d text DEFAULT 'happy'::public.mood) INHERITS (public.p); CREATE TABLE public.t (c public.mood);";

        var batch = Generate(OldTypes + tables, NewTypes + tables);
        var script = new ScriptGenerator().GenerateSqlScript(batch).ReplaceLineEndings("\n");

        Assert.IsEmpty(batch.GetUnsupportedOperations(), script);
        StringAssert.Contains(script, "ALTER TABLE \"public\".\"k\" ALTER COLUMN \"d\" DROP DEFAULT;\nALTER TABLE \"public\".\"k\" ALTER COLUMN \"d\" SET DEFAULT 'happy'::public.mood;", script);
    }

    [TestMethod]
    public void AnEnumAPartitionsColumnUsesIsRefused()
    {
        const string tables = "CREATE TABLE public.pp (id int, c public.mood) PARTITION BY RANGE (id); CREATE TABLE public.p1 PARTITION OF public.pp FOR VALUES FROM (1) TO (10);";

        var batch = Generate(OldTypes + tables, NewTypes + tables);

        StringAssert.Contains(
            batch.GetUnsupportedOperations().OfType<BlockedOperation>().Single().Message,
            "it cannot here: public.p1 uses it and is a partition or an inheritance child, whose columns pgproj does not move on their own.");
    }

    [TestMethod]
    public void AColumnTheProjectKeepsByNameIsMovedToItsNewTypeThoughAnotherIsMarkedRenamedFromIt()
    {
        // The project still has c, so c2 is a new column, not c renamed: c moves off the enum to text.
        var script = Script(OldTypes + "CREATE TABLE public.t (c public.mood);", NewTypes + "CREATE TABLE public.t (c text,\n-- @renamed-from: c\nc2 public.mood);");

        StringAssert.Contains(script, "    ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE text USING \"c\"::text;", script);
        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ADD COLUMN \"c2\" public.mood;", script);
        Assert.DoesNotContain("ALTER COLUMN \"c\" TYPE \"public\".\"mood\"", script);
    }

    [TestMethod]
    public void ADefaultOnlyColumnThatBecomesGeneratedGetsNoDefaultBack()
    {
        var script = Script(
            OldTypes + "CREATE TABLE public.t (c public.mood, d text DEFAULT 'happy'::public.mood);",
            NewTypes + "CREATE TABLE public.t (c public.mood, d text GENERATED ALWAYS AS ('x') STORED);");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"d\" DROP DEFAULT;", script);
        Assert.DoesNotContain("ALTER COLUMN \"d\" SET DEFAULT", script);
    }

    [TestMethod]
    public void ACheckTheProjectDropsIsNotCreatedAgainAfterTheRebuild()
    {
        var script = Script(OldTypes + "CREATE TABLE public.t (c public.mood, CONSTRAINT ck CHECK (c <> 'sad'));", NewTypes + "CREATE TABLE public.t (c public.mood);");

        Assert.AreEqual(1, CountOf(script, "\"ck\""), script);
        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"ck\";", script);
    }

    [TestMethod]
    public void AKeyOnTheColumnAndACheckOnAnotherAreLeftToTheRebuild()
    {
        const string table = "CREATE TABLE public.t (c public.mood UNIQUE, n int CHECK (n > 0));";

        var script = Script(OldTypes + table, NewTypes + table);

        Assert.DoesNotContain("CONSTRAINT", script);
    }

    [TestMethod]
    public void AnIndexWithAnExpressionAmongItsKeysIsRebuiltAroundTheRebuildAndAPlainOneIsNot()
    {
        const string table = "CREATE TABLE public.t (id int, c public.mood); CREATE INDEX ip ON public.t (c); CREATE INDEX im ON public.t (id, (c = 'happy'));";

        var script = Script(OldTypes + table, NewTypes + table);

        Assert.DoesNotContain("\"ip\"", script);
        Assert.IsLessThan(script.IndexOf("ALTER TYPE \"public\".\"mood\" RENAME", StringComparison.Ordinal), script.IndexOf("DROP INDEX \"public\".\"im\";", StringComparison.Ordinal), script);
        Assert.IsGreaterThan(script.IndexOf("DROP TYPE \"public\".\"mood_pgproj_old\";", StringComparison.Ordinal), script.IndexOf("CREATE INDEX \"im\" ON \"public\".\"t\"", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AViewThatReadsAColumnTheRebuildDropsIsDroppedFirst()
    {
        var oldModel = Build(OldTypes + "CREATE TABLE public.t (keep public.mood, gone public.mood); CREATE VIEW public.v AS SELECT t.keep, t.gone FROM public.t t;");
        oldModel.LiveDependencies = [new LiveDependency("view", "public.v", "public.t", "gone")];
        var newModel = Build(NewTypes + "CREATE TABLE public.t (keep public.mood); CREATE VIEW public.v AS SELECT t.keep FROM public.t t;");

        var script = new ScriptGenerator().GenerateSqlScript(Generate(oldModel, newModel));

        Assert.IsLessThan(script.IndexOf("ALTER TABLE \"public\".\"t\" DROP COLUMN \"gone\";", StringComparison.Ordinal), script.IndexOf("DROP VIEW \"public\".\"v\";", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void ACompositeRebuildIsRefusedWhenAColumnMovesOffItToACompositeItCannotRebuild()
    {
        const string types = "CREATE TYPE public.x1 AS (p int, q int); CREATE TYPE public.x2 AS (q int, p int); CREATE TYPE public.d AS (a int, m public.x2[]); ";

        var batch = Generate(
            types + "CREATE TYPE public.c AS (a int, m public.x1[]); CREATE TABLE public.a (x public.c, CONSTRAINT ck CHECK ((x).a > 0)); CREATE TABLE public.t (v public.c, w public.c);",
            types + "CREATE TYPE public.c AS (a bigint, m public.x1[]); CREATE TABLE public.a (x public.c, CONSTRAINT ck CHECK ((x).a > 0)); CREATE TABLE public.t (v public.c, w public.d);");

        var refusal = batch.GetUnsupportedOperations().OfType<BlockedOperation>().Single(static operation => operation.NodeId == "public.c").Message;
        StringAssert.Contains(
            refusal,
            "it cannot here: public.t.w moves from it to the composite type public.d, which pgproj rebuilds by field name, and cannot here: its field \"m\" is an array "
            + "of the composite type public.x1 that becomes public.x2",
            refusal);
        Assert.IsEmpty(batch.Operations.OfType<CompositeSwapOperation>());
        // Nothing is rebuilt around a refused type: a check on another table's column of it stays.
        Assert.DoesNotContain("\"ck\"", new ScriptGenerator().GenerateSqlScript(batch));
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

    private static string Script(string oldSql, string newSql) => new ScriptGenerator().GenerateSqlScript(Generate(oldSql, newSql));

    private static OperationBatch Generate(string oldSql, string newSql) => Generate(Build(oldSql), Build(newSql));

    private static OperationBatch Generate(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

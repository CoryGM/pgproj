using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-395 (the user's decision of 2026-12-04): a column moved from one composite type to another was retyped with <c>USING c::new</c>, and PostgreSQL has no
/// cast between two composite types, so publish failed. The value is now rebuilt by field name, as a composite type's rebuild does (G-119): each of the new
/// type's fields from the old field of its name, NULL when the old type has none, read back through text so each field is parsed by its new type. A null
/// column stays null and a row of nulls stays one. A nested composite field of another type is rebuilt by name too; an array column moves through its text
/// when its fields line up, and otherwise through a function made for the move.
/// </summary>
[TestClass]
public sealed class CompositeColumnMoveDeployTests
{
    private const string Types =
        "CREATE TYPE public.c1 AS (a int, b text); "
        + "CREATE TYPE public.c2 AS (b text, a int); "
        + "CREATE TYPE public.c3 AS (a int, b text, z int); "
        + "CREATE TYPE public.c4 AS (a int); "
        + "CREATE TYPE public.c5 AS (a bigint, b varchar(5)); "
        + "CREATE DOMAIN public.d_c1 AS public.c1; "
        + "CREATE DOMAIN public.d_c2 AS public.c2; "
        + "CREATE TYPE public.o1 AS (id int, n public.c1); "
        + "CREATE TYPE public.o2 AS (n public.c2, id int); "
        + "CREATE TYPE public.o3 AS (id int, n public.d_c2); "
        + "CREATE TYPE public.oa1 AS (id int, ns public.c1[]); "
        + "CREATE TYPE public.oa2 AS (id int, ns public.c2[]); "
        + "CREATE TYPE public.oa5 AS (id int, ns public.c5[]); "
        + "CREATE TYPE public.mood AS ENUM ('happy'); "
        + "CREATE TYPE public.feeling AS ENUM ('happy'); "
        + "CREATE TYPE public.e1 AS (m public.mood); "
        + "CREATE TYPE public.e2 AS (m public.feeling); ";

    [TestMethod]
    [DataRow("c1", "c2", "ROW((\"c\").\"b\", (\"c\").\"a\")::text::c2")]
    [DataRow("c1", "c3", "ROW((\"c\").\"a\", (\"c\").\"b\", NULL)::text::c3")]
    [DataRow("c1", "c4", "ROW((\"c\").\"a\")::text::c4")]
    [DataRow("c1", "c5", "ROW((\"c\").\"a\", (\"c\").\"b\")::text::c5")]
    [DataRow("d_c1", "c2", "ROW((\"c\").\"b\", (\"c\").\"a\")::text::c2")]
    [DataRow("c1", "d_c2", "ROW((\"c\").\"b\", (\"c\").\"a\")::text::d_c2")]
    [DataRow("e1", "e2", "ROW((\"c\").\"m\")::text::e2")]
    public void AColumnMovedBetweenTwoCompositesIsRebuiltByFieldName(string oldType, string newType, string row)
    {
        var script = Script(oldType, newType);

        StringAssert.Contains(
            script,
            $"ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE {newType} USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE {row} END;",
            script);
    }

    [TestMethod]
    public void ANestedCompositeOfAnotherTypeIsRebuiltByFieldNameToo()
    {
        var script = Script("o1", "o2");

        StringAssert.Contains(
            script,
            "USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE ROW("
            + "CASE WHEN (\"c\").\"n\"::text IS NULL THEN NULL ELSE ROW(((\"c\").\"n\").\"b\", ((\"c\").\"n\").\"a\")::text::\"public\".\"c2\" END, "
            + "(\"c\").\"id\")::text::o2 END;",
            script);
    }

    [TestMethod]
    public void ANestedCompositeMovedToADomainOverAnotherIsReadAsTheDomain()
    {
        var script = Script("o1", "o3");

        StringAssert.Contains(
            script,
            "ROW((\"c\").\"id\", CASE WHEN (\"c\").\"n\"::text IS NULL THEN NULL ELSE ROW(((\"c\").\"n\").\"b\", ((\"c\").\"n\").\"a\")::text::\"public\".\"d_c2\" END)::text::o3",
            script);
    }

    [TestMethod]
    public void ANestedArrayOfCompositesWhoseFieldsLineUpGoesThroughItsText()
    {
        var script = Script("oa1", "oa5");

        StringAssert.Contains(script, "ROW((\"c\").\"id\", (\"c\").\"ns\")::text::oa5", script);
    }

    [TestMethod]
    public void ANestedArrayOfCompositesWhoseFieldsDoNotLineUpIsRefusedBeforeAnythingRuns()
    {
        var batch = Generate(Build(Types + "CREATE TABLE public.t (c oa1);"), Build(Types + "CREATE TABLE public.t (c oa2);"));

        var refusal = batch.GetUnsupportedOperations().OfType<BlockedOperation>().Single().Message;
        StringAssert.Contains(refusal, "The column public.t.c moves from the composite type public.oa1 to public.oa2", refusal);
        StringAssert.Contains(refusal, "its field \"ns\" is an array of the composite type public.c1 that becomes public.c2", refusal);
        Assert.HasCount(1, batch.GetUnsupportedOperations());
        Assert.DoesNotContain("ALTER COLUMN \"c\" TYPE", new ScriptGenerator().GenerateSqlScript(batch));
    }

    [TestMethod]
    public void AnArrayWhoseFieldsLineUpGoesThroughItsText()
    {
        var script = Script("c1[]", "c5[]");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE c5[] USING \"c\"::text::c5[];", script);
    }

    [TestMethod]
    public void AnArrayWhoseFieldsDoNotLineUpMovesThroughAFunctionMadeForTheMove()
    {
        var script = Script("c1[]", "c2[]").ReplaceLineEndings("\n");

        StringAssert.Contains(script, "CREATE FUNCTION \"public\".\"c2_pgproj_move\"(v c1[], c text) RETURNS c2[] LANGUAGE plpgsql AS $pgproj_move$\n", script);
        StringAssert.Contains(
            script,
            "    RETURN ARRAY(SELECT CASE WHEN v[i]::text IS NULL THEN NULL ELSE ROW((v[i]).\"b\", (v[i]).\"a\")::text::c2 END FROM generate_subscripts(v, 1) AS i ORDER BY i);\n",
            script);
        StringAssert.Contains(
            script,
            "$pgproj_move$;\n"
            + "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE c2[] USING \"public\".\"c2_pgproj_move\"(\"c\", 'public.t.c');\n"
            + "DROP FUNCTION \"public\".\"c2_pgproj_move\"(c1[], text);",
            script);
    }

    [TestMethod]
    public void TheDefaultOfAMovedColumnIsDroppedBeforeAndSetAfter()
    {
        var script = Script("c1 DEFAULT ROW(1, 'x')::c1", "c2 DEFAULT ROW('x', 1)::c2").ReplaceLineEndings("\n");

        StringAssert.Contains(
            script,
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" DROP DEFAULT;\n"
            + "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE c2 USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE ROW((\"c\").\"b\", (\"c\").\"a\")::text::c2 END;\n"
            + "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" SET DEFAULT ROW('x', 1)::c2;",
            script);
    }

    [TestMethod]
    [DataRow("c1", "d_c1", "\"c\"::d_c1")]
    [DataRow("d_c1", "c1", "\"c\"::c1")]
    [DataRow("c1", "text", "\"c\"::text")]
    [DataRow("text", "c1", "\"c\"::c1")]
    public void AMoveThatHasACastKeepsItsUsing(string oldType, string newType, string expression)
    {
        var script = Script(oldType, newType);

        StringAssert.Contains(script, $"ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE {newType} USING {expression};", script);
    }

    [TestMethod]
    public void AMoveIsATypeChangeAndNeedsAllowDestructive()
    {
        var batch = Generate(Build(Types + "CREATE TABLE public.t (c c1);"), Build(Types + "CREATE TABLE public.t (c c4);"));

        StringAssert.Contains(batch.GetDestructiveOperations().Single().Reasons.Single(), "column \"c\" type changed (c1 -> c4)");
    }

    [TestMethod]
    public void AColumnMovedToACompositeTheSamePublishCreatesIsRebuiltByFieldName()
    {
        var oldModel = Build("CREATE TYPE public.c1 AS (a int, b text); CREATE TABLE public.t (c public.c1);");
        var newModel = Build("CREATE TYPE public.c1 AS (a int, b text); CREATE TYPE public.c2 AS (b text, a int); CREATE TABLE public.t (c public.c2);");

        var script = new ScriptGenerator().GenerateSqlScript(Generate(oldModel, newModel));

        StringAssert.Contains(script, "USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE ROW((\"c\").\"b\", (\"c\").\"a\")::text::public.c2 END;", script);
        Assert.IsLessThan(script.IndexOf("ALTER COLUMN \"c\" TYPE", StringComparison.Ordinal), script.IndexOf("CREATE TYPE \"public\".\"c2\"", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AColumnMovedOffACompositeTheSamePublishDropsIsRebuiltByFieldName()
    {
        var oldModel = Build("CREATE TYPE public.c1 AS (a int, b text); CREATE TYPE public.c2 AS (b text, a int); CREATE TABLE public.t (c public.c1);");
        var newModel = Build("CREATE TYPE public.c2 AS (b text, a int); CREATE TABLE public.t (c public.c2);");

        var script = new ScriptGenerator().GenerateSqlScript(Generate(oldModel, newModel));

        StringAssert.Contains(script, "USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE ROW((\"c\").\"b\", (\"c\").\"a\")::text::public.c2 END;", script);
        Assert.IsLessThan(script.IndexOf("DROP TYPE \"public\".\"c1\"", StringComparison.Ordinal), script.IndexOf("ALTER COLUMN \"c\" TYPE", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AColumnMovedOffACompositeThatIsRebuiltGoesStraightToItsNewType()
    {
        // a retypes a field and is rebuilt under its columns; c leaves it for b. Moving c into the rebuilt a first would need every value to fit a's new field
        // types, and a field a loses would be gone before c reached b; so the rebuild moves it straight to b, from the old type, and the table's alter leaves it.
        var oldModel = Build("CREATE TYPE public.a AS (x varchar(5), y int); CREATE TYPE public.b AS (y int, x text); CREATE TABLE public.t (c public.a, e public.a);");
        var newModel = Build("CREATE TYPE public.a AS (x varchar(10), y int); CREATE TYPE public.b AS (y int, x text); CREATE TABLE public.t (c public.b, e public.a);");

        var batch = Generate(oldModel, newModel);
        var script = new ScriptGenerator().GenerateSqlScript(batch);

        Assert.IsEmpty(batch.GetUnsupportedOperations(), script);
        StringAssert.Contains(
            script,
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.b USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE ROW((\"c\").\"y\", (\"c\").\"x\")::text::public.b END;",
            script);
        Assert.AreEqual(1, CountOf(script, "ALTER COLUMN \"c\" TYPE"), script);
        Assert.IsLessThan(script.IndexOf("DROP TYPE \"public\".\"a_pgproj_old\";", StringComparison.Ordinal), script.IndexOf("ALTER COLUMN \"c\" TYPE", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AnArrayMovedOffACompositeThatIsRebuiltReadsTheOldTypeUnderItsNewName()
    {
        var oldModel = Build("CREATE TYPE public.a AS (x varchar(5), y int); CREATE TYPE public.b AS (y int, x text); CREATE TABLE public.t (c public.a[], e public.a);");
        var newModel = Build("CREATE TYPE public.a AS (x varchar(10), y int); CREATE TYPE public.b AS (y int, x text); CREATE TABLE public.t (c public.b[], e public.a);");

        var script = new ScriptGenerator().GenerateSqlScript(Generate(oldModel, newModel));

        StringAssert.Contains(script, "CREATE FUNCTION \"public\".\"b_pgproj_move\"(v \"public\".\"a_pgproj_old\"[], c text) RETURNS public.b[]", script);
        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.b[] USING \"public\".\"b_pgproj_move\"(\"c\", 'public.t.c');", script);
        StringAssert.Contains(script, "DROP FUNCTION \"public\".\"b_pgproj_move\"(\"public\".\"a_pgproj_old\"[], text);", script);
    }

    [TestMethod]
    public void ARebuiltCompositeWhoseFieldMovesToAnotherCompositeRebuildsThatFieldByName()
    {
        // Before G-395 the field was read through its text, so x1's (p, q) were read as x2's (q, p) without an error.
        var oldModel = Build("CREATE TYPE public.x1 AS (p int, q int); CREATE TYPE public.x2 AS (q int, p int); CREATE TYPE public.a AS (n public.x1); CREATE TABLE public.t (c public.a);");
        var newModel = Build("CREATE TYPE public.x1 AS (p int, q int); CREATE TYPE public.x2 AS (q int, p int); CREATE TYPE public.a AS (n public.x2); CREATE TABLE public.t (c public.a);");

        var swap = Generate(oldModel, newModel).Operations.OfType<CompositeSwapOperation>().Single().GenerateSql();

        StringAssert.Contains(
            swap,
            "USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE ROW(CASE WHEN (\"c\").\"n\"::text IS NULL THEN NULL ELSE ROW(((\"c\").\"n\").\"q\", ((\"c\").\"n\").\"p\")::text::\"public\".\"x2\" END)::text::\"public\".\"a\" END;",
            swap);
    }

    [TestMethod]
    public void ARebuiltCompositeWhoseArrayFieldMovesToCompositesThatDoNotLineUpIsRefused()
    {
        var oldModel = Build("CREATE TYPE public.x1 AS (p int, q int); CREATE TYPE public.x2 AS (q int, p int); CREATE TYPE public.a AS (n public.x1[]); CREATE TABLE public.t (c public.a);");
        var newModel = Build("CREATE TYPE public.x1 AS (p int, q int); CREATE TYPE public.x2 AS (q int, p int); CREATE TYPE public.a AS (n public.x2[]); CREATE TABLE public.t (c public.a);");

        var batch = Generate(oldModel, newModel);

        var refusal = batch.GetUnsupportedOperations().OfType<BlockedOperation>().Single().Message;
        StringAssert.Contains(refusal, "its field \"n\" is an array of the composite type public.x1 that becomes public.x2", refusal);
        Assert.IsEmpty(batch.Operations.OfType<CompositeSwapOperation>());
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

    private static string Script(string oldColumn, string newColumn)
        => new ScriptGenerator().GenerateSqlScript(Generate(Build(Types + $"CREATE TABLE public.t (c {oldColumn});"), Build(Types + $"CREATE TABLE public.t (c {newColumn});")));

    private static OperationBatch Generate(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(
            new DiffEngine().Diff(oldModel, newModel),
            new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

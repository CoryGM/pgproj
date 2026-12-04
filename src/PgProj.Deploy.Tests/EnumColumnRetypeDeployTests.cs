using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-389: a column moved from one enum type to another was retyped with <c>USING c::new</c>, and PostgreSQL has no cast between two enum types, so publish
/// failed with <c>42846</c>. A move between two different enums, written as the enum itself or as a domain over it, alone or as an array, now goes through
/// text: <c>USING c::text::new</c> (<c>c::text[]::new[]</c> for an array). A move that already worked keeps the <c>USING</c> it had.
/// </summary>
[TestClass]
public sealed class EnumColumnRetypeDeployTests
{
    private const string Types =
        "CREATE SCHEMA s; "
        + "CREATE TYPE public.mood AS ENUM ('happy', 'sad'); "
        + "CREATE TYPE public.feeling AS ENUM ('happy', 'sad'); "
        + "CREATE TYPE public.\"Mood\" AS ENUM ('happy', 'sad'); "
        + "CREATE TYPE s.mood AS ENUM ('happy', 'sad'); "
        + "CREATE DOMAIN public.d_mood AS public.mood; "
        + "CREATE DOMAIN public.d_feeling AS public.feeling; "
        + "CREATE DOMAIN public.dd_feeling AS public.d_feeling; "
        + "CREATE DOMAIN public.d_moods AS public.mood[]; "
        + "CREATE DOMAIN public.d_text AS text; "
        + "CREATE TYPE public.r_int AS RANGE (subtype = int4); "
        + "CREATE DOMAIN public.d_range AS int4range; "
        + "CREATE TYPE public.c1 AS (a int, b text); "
        + "CREATE TYPE public.c2 AS (a int, b text); ";

    [TestMethod]
    [DataRow("mood", "feeling", "\"c\"::text::feeling")]
    [DataRow("\"Mood\"", "mood", "\"c\"::text::mood")]
    [DataRow("public.mood", "s.mood", "\"c\"::text::s.mood")]
    [DataRow("mood", "d_feeling", "\"c\"::text::d_feeling")]
    [DataRow("d_feeling", "mood", "\"c\"::text::mood")]
    [DataRow("d_mood", "d_feeling", "\"c\"::text::d_feeling")]
    [DataRow("mood", "dd_feeling", "\"c\"::text::dd_feeling")]
    [DataRow("mood[]", "feeling[]", "\"c\"::text[]::feeling[]")]
    [DataRow("d_mood[]", "feeling[]", "\"c\"::text[]::feeling[]")]
    [DataRow("d_moods", "feeling[]", "\"c\"::text[]::feeling[]")]
    [DataRow("feeling[]", "d_moods", "\"c\"::text[]::d_moods")]
    public void AColumnMovedBetweenTwoEnumsGoesThroughText(string oldType, string newType, string expression)
    {
        var script = Script(oldType, newType);

        StringAssert.Contains(script, $"ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE {newType} USING {expression};", script);
    }

    [TestMethod]
    [DataRow("int4range", "int8range", "\"c\"::text::int8range")]
    [DataRow("int8range", "r_int", "\"c\"::text::r_int")]
    [DataRow("r_int", "pg_catalog.int4range", "\"c\"::text::pg_catalog.int4range")]
    [DataRow("d_range", "int8range", "\"c\"::text::int8range")]
    [DataRow("int4range[]", "int8range[]", "\"c\"::text[]::int8range[]")]
    [DataRow("int4multirange", "int8multirange", "\"c\"::text::int8multirange")]
    public void AColumnMovedBetweenTwoRangesGoesThroughText(string oldType, string newType, string expression)
    {
        var script = Script(oldType, newType);

        StringAssert.Contains(script, $"ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE {newType} USING {expression};", script);
    }

    [TestMethod]
    [DataRow("integer", "bigint", "\"c\"::bigint")]
    [DataRow("int4range", "d_range", "\"c\"::d_range")]
    [DataRow("int4range", "int4multirange", "\"c\"::int4multirange")]
    [DataRow("text", "mood", "\"c\"::mood")]
    [DataRow("mood", "text", "\"c\"::text")]
    [DataRow("mood", "d_mood", "\"c\"::d_mood")]
    [DataRow("d_mood", "mood", "\"c\"::mood")]
    [DataRow("mood", "d_text", "\"c\"::d_text")]
    [DataRow("text[]", "mood[]", "\"c\"::mood[]")]
    public void AMoveThatAlreadyWorkedKeepsItsUsing(string oldType, string newType, string expression)
    {
        var script = Script(oldType, newType);

        StringAssert.Contains(script, $"ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE {newType} USING {expression};", script);
    }

    [TestMethod]
    public void ACompositeMoveIsNotBridged()
    {
        // Through text a composite's fields would be matched by position, not by name: (a, b) read as (b, a) without an error. Left as it was.
        var script = Script("c1", "c2");

        StringAssert.Contains(script, "ALTER COLUMN \"c\" TYPE c2 USING \"c\"::c2;", script);
    }

    [TestMethod]
    public void TheDefaultOfAColumnMovedThroughTextIsDroppedBeforeAndSetAfter()
    {
        var script = Script("mood DEFAULT 'happy'", "feeling DEFAULT 'happy'").ReplaceLineEndings("\n");

        StringAssert.Contains(
            script,
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" DROP DEFAULT;\n"
            + "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE feeling USING \"c\"::text::feeling;\n"
            + "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" SET DEFAULT 'happy';",
            script);
    }

    [TestMethod]
    public void TheDefaultOfAColumnMovedThroughTextIsDroppedWhenTheProjectHasNone()
    {
        var script = Script("mood DEFAULT 'happy'", "feeling").ReplaceLineEndings("\n");

        StringAssert.Contains(script, "ALTER COLUMN \"c\" DROP DEFAULT;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE feeling USING \"c\"::text::feeling;", script);
        Assert.AreEqual(1, CountOf(script, "DROP DEFAULT"), script);
        Assert.AreEqual(0, CountOf(script, "SET DEFAULT"), script);
    }

    [TestMethod]
    public void ATextColumnWhoseDefaultNamesAnEnumIsNotTakenForAnEnum()
    {
        // The column's types include the one its default casts to; only its own type decides the move.
        var script = Script("text DEFAULT 'happy'::mood", "feeling DEFAULT 'happy'::feeling");

        StringAssert.Contains(script, "ALTER COLUMN \"c\" TYPE feeling USING \"c\"::feeling;", script);
    }

    [TestMethod]
    public void AColumnMovedToAnEnumTheSamePublishCreatesGoesThroughText()
    {
        var oldModel = Build("CREATE TYPE public.mood AS ENUM ('happy'); CREATE TABLE public.t (c public.mood);");
        var newModel = Build("CREATE TYPE public.mood AS ENUM ('happy'); CREATE TYPE public.feeling AS ENUM ('happy'); CREATE TABLE public.t (c public.feeling);");

        var script = new ScriptGenerator().GenerateSqlScript(Generate(oldModel, newModel));

        StringAssert.Contains(script, "ALTER COLUMN \"c\" TYPE public.feeling USING \"c\"::text::public.feeling;", script);
    }

    [TestMethod]
    public void AColumnMovedOffAnEnumTheSamePublishDropsGoesThroughText()
    {
        var oldModel = Build("CREATE TYPE public.mood AS ENUM ('happy'); CREATE TYPE public.feeling AS ENUM ('happy'); CREATE TABLE public.t (c public.mood);");
        var newModel = Build("CREATE TYPE public.feeling AS ENUM ('happy'); CREATE TABLE public.t (c public.feeling);");

        var script = new ScriptGenerator().GenerateSqlScript(Generate(oldModel, newModel));

        StringAssert.Contains(script, "ALTER COLUMN \"c\" TYPE public.feeling USING \"c\"::text::public.feeling;", script);
    }

    [TestMethod]
    public void AColumnMovedOffAnEnumThatIsRebuiltGoesStraightToItsNewType()
    {
        // mood loses 'sad' and is rebuilt under its columns; c leaves it for feeling, which keeps 'sad'. Moving c into the rebuilt mood first would fail
        // on a row holding 'sad', so the rebuild moves it straight to feeling, through text, and the table's alter leaves it.
        var oldModel = Build("CREATE TYPE public.mood AS ENUM ('happy', 'sad'); CREATE TYPE public.feeling AS ENUM ('happy', 'sad'); CREATE TABLE public.t (c public.mood, e public.mood);");
        var newModel = Build("CREATE TYPE public.mood AS ENUM ('happy'); CREATE TYPE public.feeling AS ENUM ('happy', 'sad'); CREATE TABLE public.t (c public.feeling, e public.mood);");

        var batch = Generate(oldModel, newModel);
        var script = new ScriptGenerator().GenerateSqlScript(batch);

        Assert.IsEmpty(batch.GetUnsupportedOperations(), script);
        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.feeling USING \"c\"::text::public.feeling;", script);
        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"e\" TYPE \"public\".\"mood\" USING \"e\"::text::\"public\".\"mood\";", script);
        Assert.IsFalse(script.Contains("ALTER COLUMN \"c\" TYPE \"public\".\"mood\"", StringComparison.Ordinal), script);
        Assert.AreEqual(1, CountOf(script, "ALTER COLUMN \"c\" TYPE"), script);
        Assert.IsLessThan(script.IndexOf("DROP TYPE \"public\".\"mood_pgproj_old\";", StringComparison.Ordinal), script.IndexOf("ALTER COLUMN \"c\" TYPE", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AColumnMovedOntoAnEnumThatIsRebuiltGoesThroughText()
    {
        var oldModel = Build("CREATE TYPE public.mood AS ENUM ('happy', 'sad'); CREATE TYPE public.feeling AS ENUM ('happy', 'sad'); CREATE TABLE public.t (d public.feeling, e public.mood);");
        var newModel = Build("CREATE TYPE public.mood AS ENUM ('happy'); CREATE TYPE public.feeling AS ENUM ('happy', 'sad'); CREATE TABLE public.t (d public.mood, e public.mood);");

        var script = new ScriptGenerator().GenerateSqlScript(Generate(oldModel, newModel));

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"d\" TYPE public.mood USING \"d\"::text::public.mood;", script);
        Assert.IsLessThan(script.IndexOf("ALTER COLUMN \"d\" TYPE", StringComparison.Ordinal), script.IndexOf("CREATE TYPE \"public\".\"mood\"", StringComparison.Ordinal), script);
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

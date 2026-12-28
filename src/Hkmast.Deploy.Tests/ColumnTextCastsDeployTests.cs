// G-459 (package P6)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// Which column moves go through text (G-389) and which are rebuilt by field name (G-395): every built-in range and multirange, a renamed column, a type the
/// publish changes or drops, a name qualified with a schema whose type another schema has too, and the moves that are neither (an array to a single value, two
/// base types).
/// </summary>
[TestClass]
public sealed class ColumnTextCastsDeployTests
{
    private const string Enums = "CREATE SCHEMA s; CREATE TYPE public.mood AS ENUM ('a'); CREATE TYPE s.mood AS ENUM ('a'); CREATE TYPE public.feeling AS ENUM ('a'); ";

    private const string Composites =
        "CREATE TYPE public.c1 AS (a int, b text); "
        + "CREATE TYPE public.c2 AS (b text, a int); "
        + "CREATE DOMAIN public.d_c2s AS public.c2[]; "
        + "CREATE TYPE public.e1 AS (); "
        + "CREATE TYPE public.e2 AS (); "
        + "CREATE TYPE public.x1 AS (p int, q int); "
        + "CREATE TYPE public.x2 AS (q int, p int); ";

    [TestMethod]
    [DataRow("numrange", "int4range")]
    [DataRow("tsrange", "daterange")]
    [DataRow("tstzrange", "daterange")]
    [DataRow("daterange", "tsrange")]
    [DataRow("nummultirange", "int4multirange")]
    [DataRow("tsmultirange", "datemultirange")]
    [DataRow("tstzmultirange", "datemultirange")]
    [DataRow("datemultirange", "tsmultirange")]
    public void EveryBuiltInRangeAndMultirangeMovesToAnotherThroughText(string oldType, string newType)
    {
        var script = Script(string.Empty, $"CREATE TABLE public.t (c {oldType});", $"CREATE TABLE public.t (c {newType});");

        StringAssert.Contains(script, $"ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE {newType} USING \"c\"::text::{newType};", script);
    }

    [TestMethod]
    public void ARenamedColumnMovedBetweenTwoEnumsGoesThroughText()
    {
        var script = Script(Enums, "CREATE TABLE public.t (c public.mood);", "CREATE TABLE public.t (\n-- @renamed-from: c\nd public.feeling);");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"d\" TYPE public.feeling USING \"d\"::text::public.feeling;", script);
    }

    [TestMethod]
    public void ARenamedColumnMovedBetweenTwoCompositesIsRebuiltByFieldName()
    {
        var script = Script(Composites, "CREATE TABLE public.t (c public.c1);", "CREATE TABLE public.t (\n-- @renamed-from: c\nd public.c2);");

        StringAssert.Contains(
            script,
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"d\" TYPE public.c2 USING CASE WHEN \"d\"::text IS NULL THEN NULL ELSE ROW((\"d\").\"b\", (\"d\").\"a\")::text::public.c2 END;",
            script);
    }

    [TestMethod]
    public void AColumnOfADomainThePublishMovesToAnotherEnumIsReadAsTheDomainWas()
    {
        // The domain d is over mood in the database and over feeling in the project: the column's old values are moods, so its move to feeling needs text.
        var script = Script(
            Enums,
            "CREATE DOMAIN public.d AS public.mood; CREATE TABLE public.t (c public.d);",
            "CREATE DOMAIN public.d AS public.feeling; CREATE TABLE public.t (c public.feeling);");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.feeling USING \"c\"::text::public.feeling;", script);
    }

    [TestMethod]
    public void AnEnumThePublishDropsIsKnownWhenTheGraphHoldsOnlyTheProject()
    {
        var oldModel = Build(Enums + "CREATE TABLE public.t (c public.mood);");
        var newModel = Build("CREATE SCHEMA s; CREATE TYPE public.feeling AS ENUM ('a'); CREATE TABLE public.t (c public.feeling);");

        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(newModel));
        var script = new ScriptGenerator().GenerateSqlScript(batch);

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.feeling USING \"c\"::text::public.feeling;", script);
    }

    [TestMethod]
    public void AQualifiedTypeIsTheOneOfItsSchemaWhenTheDefaultNamesAnotherOfTheSameName()
    {
        // The column's types list the default's public.mood before its own s.mood: the schema decides which is the column's.
        var script = Script(Enums, "CREATE TABLE public.t (c public.mood DEFAULT 'a');", "CREATE TABLE public.t (c s.mood DEFAULT 'a'::public.mood::text::s.mood);");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE s.mood USING \"c\"::text::s.mood;", script);
    }

    [TestMethod]
    public void ANestedFieldQualifiedWithASchemaIsReadAsThatSchemasType()
    {
        // o1's fields name public.n1 before s.n1: y is s.n1's (q, p), rebuilt as s.n2's (p, q), not public.n1's z.
        const string types =
            "CREATE SCHEMA s; CREATE TYPE public.n1 AS (z int); CREATE TYPE s.n1 AS (q int, p int); CREATE TYPE s.n2 AS (p int, q int); "
            + "CREATE TYPE public.o1 AS (x public.n1, y s.n1); CREATE TYPE public.o2 AS (x public.n1, y s.n2); ";

        var script = Script(types, "CREATE TABLE public.t (c public.o1);", "CREATE TABLE public.t (c public.o2);");

        StringAssert.Contains(
            script,
            "USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE ROW((\"c\").\"x\", "
            + "CASE WHEN (\"c\").\"y\"::text IS NULL THEN NULL ELSE ROW(((\"c\").\"y\").\"p\", ((\"c\").\"y\").\"q\")::text::\"s\".\"n2\" END)::text::public.o2 END;",
            script);
    }

    [TestMethod]
    public void ANestedFieldWrittenInCapitalsIsRebuiltByFieldName()
    {
        const string types =
            "CREATE TYPE public.x1 AS (p int, q int); CREATE TYPE public.x2 AS (q int, p int); "
            + "CREATE TYPE public.o1 AS (n PUBLIC.X1); CREATE TYPE public.o2 AS (n PUBLIC.X2); ";

        var script = Script(types, "CREATE TABLE public.t (c public.o1);", "CREATE TABLE public.t (c public.o2);");

        StringAssert.Contains(
            script,
            "ROW(CASE WHEN (\"c\").\"n\"::text IS NULL THEN NULL ELSE ROW(((\"c\").\"n\").\"q\", ((\"c\").\"n\").\"p\")::text::\"public\".\"x2\" END)::text::public.o2",
            script);
    }

    [TestMethod]
    public void AnArrayMovedToASingleCompositeValueIsNotRebuiltByFieldName()
    {
        var script = Script(Composites, "CREATE TABLE public.t (c public.c1[]);", "CREATE TABLE public.t (c public.c2);");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.c2 USING \"c\"::public.c2;", script);
        Assert.DoesNotContain("hkmast_move", script);
        Assert.DoesNotContain("ROW(", script);
    }

    [TestMethod]
    public void AnArrayMovedToADomainOverAnArrayRebuildsEachElementAsTheCompositeUnderTheDomain()
    {
        var script = Script(Composites, "CREATE TABLE public.t (c public.c1[]);", "CREATE TABLE public.t (c public.d_c2s);");

        StringAssert.Contains(script, "CREATE FUNCTION \"public\".\"c2_hkmast_move\"(v public.c1[], c text) RETURNS public.d_c2s LANGUAGE plpgsql", script);
        StringAssert.Contains(script, "ROW((v[i]).\"b\", (v[i]).\"a\")::text::\"public\".\"c2\" END FROM generate_subscripts(v, 1) AS i ORDER BY i);", script);
        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.d_c2s USING \"public\".\"c2_hkmast_move\"(\"c\", 'public.t.c');", script);
    }

    [TestMethod]
    public void AColumnMovedBetweenTwoEmptyCompositesIsRebuiltAsAnEmptyRow()
    {
        var script = Script(Composites, "CREATE TABLE public.t (c public.e1);", "CREATE TABLE public.t (c public.e2);");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.e2 USING CASE WHEN \"c\"::text IS NULL THEN NULL ELSE ROW()::text::public.e2 END;", script);
    }

    [TestMethod]
    public void AColumnMovedBetweenTwoBaseTypesKeepsItsCast()
    {
        const string types =
            "CREATE FUNCTION public.b1_in(cstring) RETURNS public.b1 LANGUAGE internal AS 'int4in'; "
            + "CREATE FUNCTION public.b1_out(public.b1) RETURNS cstring LANGUAGE internal AS 'int4out'; "
            + "CREATE TYPE public.b1 (INPUT = public.b1_in, OUTPUT = public.b1_out); "
            + "CREATE FUNCTION public.b2_in(cstring) RETURNS public.b2 LANGUAGE internal AS 'int4in'; "
            + "CREATE FUNCTION public.b2_out(public.b2) RETURNS cstring LANGUAGE internal AS 'int4out'; "
            + "CREATE TYPE public.b2 (INPUT = public.b2_in, OUTPUT = public.b2_out); ";

        var script = Script(types, "CREATE TABLE public.t (c public.b1);", "CREATE TABLE public.t (c public.b2);");

        StringAssert.Contains(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.b2 USING \"c\"::public.b2;", script);
        Assert.DoesNotContain("ROW(", script);
    }

    [TestMethod]
    public void AFieldMovedFromAnArrayOfCompositesToASingleCompositeIsRefused()
    {
        const string types = "CREATE TYPE public.o1 AS (m public.x1[]); CREATE TYPE public.o2 AS (m public.x2); ";

        var batch = Generate(Build(Composites + types + "CREATE TABLE public.t (c public.o1);"), Build(Composites + types + "CREATE TABLE public.t (c public.o2);"));

        var refusal = batch.GetUnsupportedOperations().OfType<BlockedOperation>().Single().Message;
        StringAssert.Contains(
            refusal,
            "it cannot here: its field \"m\" is an array of the composite type public.x1 that becomes public.x2, whose fields do not line up by name and order, "
            + "and hkmast does not rebuild an array inside a composite value.",
            refusal);
    }

    [TestMethod]
    public void EveryFieldThatCannotBeRebuiltIsNamedInTheRefusal()
    {
        const string types = "CREATE TYPE public.o1 AS (m public.x1[], n public.x1[]); CREATE TYPE public.o2 AS (m public.x2[], n public.x2[]); ";

        var batch = Generate(Build(Composites + types + "CREATE TABLE public.t (c public.o1);"), Build(Composites + types + "CREATE TABLE public.t (c public.o2);"));

        var refusal = batch.GetUnsupportedOperations().OfType<BlockedOperation>().Single().Message;
        StringAssert.Contains(
            refusal,
            "hkmast does not rebuild an array inside a composite value; its field \"n\" is an array of the composite type public.x1 that becomes public.x2",
            refusal);
    }

    private static string Script(string types, string oldTable, string newTable)
        => new ScriptGenerator().GenerateSqlScript(Generate(Build(types + oldTable), Build(types + newTable)));

    private static OperationBatch Generate(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(
            new DiffEngine().Diff(oldModel, newModel),
            new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

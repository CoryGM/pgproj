// G-459 (package P6)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// A composite type that retypes a field under table columns (G-119): when it is rebuilt, when it is refused and why (a domain over it, a typed table of it,
/// a child table's column, an array field that cannot be rebuilt), and that a refused rebuild touches nothing it would have moved; the reasons a rebuild is
/// destructive; and the function an array column moved to another composite type goes through (G-395).
/// </summary>
[TestClass]
public sealed class CompositeSwapRefusalDeployTests
{
    private const string Refusal =
        "The composite type public.c retypes a field while columns use it, which PostgreSQL cannot do in place, so hkmast rebuilds the type under those columns; "
        + "it cannot here: {0}. Change that use first, or make the change by hand: rename the type, create the new one, change the columns to it "
        + "(ALTER COLUMN ... TYPE ... USING ROW((column).field, ...)::text::new_type), and drop the old type. Adding and dropping a field are done in place.";

    [TestMethod]
    public void ACompositeADomainUsesIsRefusedAndNothingIsMoved()
    {
        var batch = Generate(
            "CREATE TYPE public.c AS (a int, b text); CREATE DOMAIN public.dc AS public.c; CREATE TABLE public.t (v public.c CHECK ((v).a > 0));",
            "CREATE TYPE public.c AS (a bigint, b text); CREATE DOMAIN public.dc AS public.c; CREATE TABLE public.t (v public.c CHECK ((v).a > 0));");

        AssertRefusedAlone(batch, "public.dc uses it, and hkmast rebuilds a composite type only under table columns, not under a domain, another composite type, or a routine");
    }

    [TestMethod]
    public void ACompositeATypedTableIsOfInTheProjectIsRefusedAndNothingIsMoved()
    {
        var batch = Generate(
            "CREATE TYPE public.c AS (a int, b text); CREATE TABLE public.t (v public.c CHECK ((v).a > 0));",
            "CREATE TYPE public.c AS (a bigint, b text); CREATE TABLE public.t (v public.c CHECK ((v).a > 0)); CREATE TABLE public.tt OF public.c;");

        AssertRefusedAlone(batch, "a typed table is of it, which cannot be moved to another type");
    }

    [TestMethod]
    public void ACompositeWithTwoArrayFieldsThatCannotBeRebuiltNamesBothAndNothingIsMoved()
    {
        const string types = "CREATE TYPE public.x1 AS (p int, q int); CREATE TYPE public.x2 AS (q int, p int); ";
        var batch = Generate(
            types + "CREATE TYPE public.c AS (a int, m public.x1[], n public.x1[]); CREATE TABLE public.t (v public.c CHECK ((v).a > 0));",
            types + "CREATE TYPE public.c AS (a bigint, m public.x2[], n public.x2[]); CREATE TABLE public.t (v public.c CHECK ((v).a > 0));");

        AssertRefusedAlone(
            batch,
            "its field \"m\" is an array of the composite type public.x1 that becomes public.x2, whose fields do not line up by name and order, and hkmast does not "
            + "rebuild an array inside a composite value; its field \"n\" is an array of the composite type public.x1 that becomes public.x2, whose fields do not "
            + "line up by name and order, and hkmast does not rebuild an array inside a composite value");
    }

    [TestMethod]
    public void ACompositeAnInheritanceChildsColumnUsesIsRefused()
    {
        var batch = Generate(
            "CREATE TYPE public.c AS (a int, b text); CREATE TABLE public.p (id int); CREATE TABLE public.k (v public.c) INHERITS (public.p);",
            "CREATE TYPE public.c AS (a bigint, b text); CREATE TABLE public.p (id int); CREATE TABLE public.k (v public.c) INHERITS (public.p);");

        AssertRefusedAlone(batch, "public.k uses it and is a partition or an inheritance child, whose columns hkmast does not move on their own");
    }

    [TestMethod]
    public void AFieldOnlyRespelledDoesNotRebuildTheTypeWhenAnotherFieldIsAdded()
    {
        var script = Script(
            "CREATE TYPE public.c AS (a int4, b text); CREATE TABLE public.t (v public.c);",
            "CREATE TYPE public.c AS (a integer, b text, z int); CREATE TABLE public.t (v public.c);");

        Assert.AreEqual("ALTER TYPE \"public\".\"c\" ADD ATTRIBUTE \"z\" int;", script.Trim(), script);
    }

    [TestMethod]
    public void TheMoveOfARebuiltCompositesColumnsSaysWhatItDoes()
    {
        var swap = Generate(
            "CREATE TYPE public.c AS (a int, b text); CREATE TABLE public.t (v public.c);",
            "CREATE TYPE public.c AS (a bigint, b text); CREATE TABLE public.t (v public.c);").Operations.OfType<CompositeSwapOperation>().Single();

        Assert.AreEqual("The columns of public.c move to the new type, each field by name and through its text; a value that does not fit stops the publish.", swap.Reason);
    }

    [TestMethod]
    public void ARebuildIsDestructiveForADroppedFieldAndANarrowedOneNotARespelledOne()
    {
        var oldType = Type("CREATE TYPE public.c AS (a VARCHAR(10), b int4, d int);");
        var newType = Type("CREATE TYPE public.c AS (a VARCHAR(5), b integer);");

        var reasons = CompositeSwapOperation.GetDestructiveReasons(oldType, newType);

        CollectionAssert.AreEqual(
            new[]
            {
                "field \"d\" of composite type \"public\".\"c\" dropped; the values it holds in stored rows are lost",
                "field \"a\" of composite type public.c changes from VARCHAR(10) to VARCHAR(5), which may not hold every value: a stored value that does not fit "
                + "stops the publish, and a number or time may be rounded",
            },
            reasons.ToArray(),
            string.Join("\n", reasons));
    }

    [TestMethod]
    public void ADestructiveReasonNamesATypeWithoutASchemaAloneAndAFieldWithoutItsTextByItsType()
    {
        var oldType = WithField(Type("CREATE TYPE public.c AS (a VARCHAR(10));"), comparable: "keep", rawType: null);
        var newType = WithField(Type("CREATE TYPE public.c AS (a VARCHAR(5));"), comparable: "keep", rawType: null) with { SchemaName = null };

        var reasons = CompositeSwapOperation.GetDestructiveReasons(oldType, newType);

        StringAssert.StartsWith(reasons.Single(), "field \"a\" of composite type c changes from varchar(10) to varchar(5), which may not hold every value", reasons.Single());
    }

    [TestMethod]
    public void AFieldWithoutAComparableTypeIsComparedByItsTypeThenItsText()
    {
        var oldType = Type("CREATE TYPE public.c AS (a int4);");
        var newType = Type("CREATE TYPE public.c AS (a integer);");

        // Without the comparable type, int4 and integer are told apart by the type as written, then by the raw text, and a field with neither by nothing.
        Assert.HasCount(1, CompositeSwapOperation.GetDestructiveReasons(WithField(oldType, comparable: null), WithField(newType, comparable: null)));
        Assert.HasCount(1, CompositeSwapOperation.GetDestructiveReasons(WithField(oldType, comparable: null, dataType: null), WithField(newType, comparable: null, dataType: null)));
        Assert.IsEmpty(CompositeSwapOperation.GetDestructiveReasons(
            WithField(oldType, comparable: null, dataType: null, rawType: null),
            WithField(newType, comparable: null, dataType: null, rawType: null)));
        Assert.IsEmpty(CompositeSwapOperation.GetDestructiveReasons(oldType, newType));
    }

    [TestMethod]
    public void TheDestructiveReasonsNeedBothTypes()
    {
        var type = Type("CREATE TYPE public.c AS (a int);");

        Assert.AreEqual("oldType", Assert.ThrowsExactly<ArgumentNullException>(() => CompositeSwapOperation.GetDestructiveReasons(null!, type)).ParamName);
        Assert.AreEqual("newType", Assert.ThrowsExactly<ArgumentNullException>(() => CompositeSwapOperation.GetDestructiveReasons(type, null!)).ParamName);
    }

    [TestMethod]
    public void AnArrayOfCompositesWithANestedFieldRebuiltByNameMovesThroughAFunction()
    {
        const string types =
            "CREATE TYPE public.c1 AS (a int, b text); CREATE TYPE public.c2 AS (b text, a int); "
            + "CREATE TYPE public.o1 AS (id int, n public.c1); CREATE TYPE public.o2 AS (id int, n public.c2); ";

        var script = Script(types + "CREATE TABLE public.t (c public.o1[]);", types + "CREATE TABLE public.t (c public.o2[]);").ReplaceLineEndings("\n");

        StringAssert.Contains(
            script,
            "CREATE FUNCTION \"public\".\"o2_hkmast_move\"(v public.o1[], c text) RETURNS public.o2[] LANGUAGE plpgsql AS $hkmast_move$\n"
            + "BEGIN\n"
            + "    IF v IS NULL THEN RETURN NULL; END IF;\n"
            + "    IF array_ndims(v) IS NULL THEN RETURN '{}'; END IF;\n"
            + "    IF array_ndims(v) > 1 THEN\n"
            + "        RAISE EXCEPTION 'the column % holds a multi-dimensional array, which hkmast does not move to the composite type %', c, 'public.o2'\n"
            + "            USING ERRCODE = 'feature_not_supported', HINT = 'Change the column by hand (ALTER TABLE ... ALTER COLUMN ... TYPE ... USING ...), or keep the type.';\n"
            + "    END IF;\n"
            + "    RETURN ARRAY(SELECT CASE WHEN v[i]::text IS NULL THEN NULL ELSE ROW((v[i]).\"id\", CASE WHEN (v[i]).\"n\"::text IS NULL THEN NULL "
            + "ELSE ROW(((v[i]).\"n\").\"b\", ((v[i]).\"n\").\"a\")::text::\"public\".\"c2\" END)::text::public.o2 END FROM generate_subscripts(v, 1) AS i ORDER BY i);\n"
            + "END\n"
            + "$hkmast_move$;\n"
            + "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" TYPE public.o2[] USING \"public\".\"o2_hkmast_move\"(\"c\", 'public.t.c');\n"
            + "DROP FUNCTION \"public\".\"o2_hkmast_move\"(public.o1[], text);",
            script);
    }

    private static void AssertRefusedAlone(OperationBatch batch, string reason)
    {
        var script = new ScriptGenerator().GenerateSqlScript(batch);
        Assert.AreEqual(string.Format(System.Globalization.CultureInfo.InvariantCulture, Refusal, reason), batch.GetUnsupportedOperations().OfType<BlockedOperation>().Single().Message);
        Assert.IsEmpty(batch.Operations.OfType<CompositeSwapOperation>(), script);
        Assert.DoesNotContain("hkmast_old", script);
        Assert.DoesNotContain("DROP CONSTRAINT", script);
    }

    private static CompositeTypeFieldDefinition Field(TypeDefinition type) => type.CompositeFields.Single();

    private static TypeDefinition WithField(TypeDefinition type, string? comparable, string? dataType = "keep", string? rawType = "keep")
        => type with
        {
            CompositeFields =
            [
                Field(type) with
                {
                    ComparableType = comparable == "keep" ? Field(type).ComparableType : comparable,
                    DataType = dataType == "keep" ? Field(type).DataType : dataType,
                    RawType = rawType == "keep" ? Field(type).RawType : rawType,
                },
            ],
        };

    private static TypeDefinition Type(string sql) => Build(sql).Types.Values.Single();

    private static string Script(string oldSql, string newSql) => new ScriptGenerator().GenerateSqlScript(Generate(oldSql, newSql));

    private static OperationBatch Generate(string oldSql, string newSql)
    {
        var oldModel = Build(oldSql);
        var newModel = Build(newSql);
        return new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

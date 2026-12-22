// G-459 (package P1)
using Hkmast.Diff;
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.CreateSqlSupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-459: the <c>CREATE AGGREGATE</c>, <c>CREATE POLICY</c>, <c>CREATE RULE</c> and <c>CREATE EVENT TRIGGER</c> <c>publish</c> writes, found by mutation testing: every
/// option of an aggregate in the documented order, a flag set to false left out, the sort operator, ordered-set and hypothetical-set arguments, a policy's roles and clauses,
/// and the objects refused when the model lacks what their statement needs.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AggregatePolicyRuleCreateSqlDeployTests
{
    [TestMethod]
    public void AnAggregatesOptionsAreWrittenInTheDocumentedOrder()
    {
        const string sql = "CREATE AGGREGATE public.ag (int) (MINITCOND = '0', PARALLEL = SAFE, MFINALFUNC_MODIFY = SHAREABLE, MFINALFUNC_EXTRA, MFINALFUNC = public.mfin, MSSPACE = 8, "
            + "MSTYPE = int, MINVFUNC = int4mi, MSFUNC = int4pl, INITCOND = '0', DESERIALFUNC = public.deser, SERIALFUNC = public.ser, COMBINEFUNC = int4pl, "
            + "FINALFUNC_MODIFY = READ_ONLY, FINALFUNC_EXTRA, FINALFUNC = public.fin, SSPACE = 16, STYPE = int, SFUNC = int4pl);";

        Assert.AreEqual(
            "CREATE AGGREGATE \"public\".\"ag\" (int) (\n"
                + "    SFUNC = \"int4pl\",\n    STYPE = int,\n    SSPACE = 16,\n    FINALFUNC = \"public\".\"fin\",\n    FINALFUNC_EXTRA,\n    FINALFUNC_MODIFY = READ_ONLY,\n"
                + "    COMBINEFUNC = \"int4pl\",\n    SERIALFUNC = \"public\".\"ser\",\n    DESERIALFUNC = \"public\".\"deser\",\n    INITCOND = '0',\n"
                + "    MSFUNC = \"int4pl\",\n    MINVFUNC = \"int4mi\",\n    MSTYPE = int,\n    MSSPACE = 8,\n    MFINALFUNC = \"public\".\"mfin\",\n    MFINALFUNC_EXTRA,\n"
                + "    MFINALFUNC_MODIFY = SHAREABLE,\n    MINITCOND = '0',\n    PARALLEL = SAFE\n);",
            CreateSql(sql, "public.ag(int4)"));
    }

    [TestMethod]
    public void AnAggregateFlagSetToFalseIsLeftOutAndTheSortOperatorIsWrittenAsAnOperator()
    {
        const string sql = """
            CREATE AGGREGATE public.ag2 (int) (SFUNC = int4pl, STYPE = int, FINALFUNC_EXTRA = false, SORTOP = OPERATOR(public.>));
            CREATE AGGREGATE public.ag3 (int) (SFUNC = int4pl, STYPE = int, SORTOP = >);
            """;

        Assert.AreEqual("CREATE AGGREGATE \"public\".\"ag2\" (int) (\n    SFUNC = \"int4pl\",\n    STYPE = int,\n    SORTOP = OPERATOR(\"public\".>)\n);", CreateSql(sql, "public.ag2(int4)"));
        Assert.AreEqual("CREATE AGGREGATE \"public\".\"ag3\" (int) (\n    SFUNC = \"int4pl\",\n    STYPE = int,\n    SORTOP = OPERATOR(>)\n);", CreateSql(sql, "public.ag3(int4)"));
    }

    [TestMethod]
    public void AnAggregateWithoutACommentIsWrittenAloneAndOneWithACommentIsCommented()
    {
        const string sql = "CREATE AGGREGATE public.na (int, text) (SFUNC = f, STYPE = int);\nCREATE AGGREGATE public.nb (int) (SFUNC = f, STYPE = int);\nCOMMENT ON AGGREGATE public.nb (int) IS 'x';";

        Assert.AreEqual("CREATE AGGREGATE \"public\".\"na\" (int, text) (\n    SFUNC = \"f\",\n    STYPE = int\n);", CreateSql(sql, "public.na(int4,text)"));
        Assert.AreEqual(
            "CREATE AGGREGATE \"public\".\"nb\" (int) (\n    SFUNC = \"f\",\n    STYPE = int\n);\nCOMMENT ON AGGREGATE \"public\".\"nb\" (int) IS 'x';",
            CreateSql(sql, "public.nb(int4)"));
    }

    [TestMethod]
    public void AnAggregateKnownWithoutItsArgumentNamesIsWrittenWithItsTypesAlone()
    {
        var aggregate = Build("CREATE AGGREGATE public.na (x int, y text) (SFUNC = f, STYPE = int);").Aggregates.Values.Single();

        Assert.AreEqual(
            "CREATE AGGREGATE \"public\".\"na\" (int, text) (\n    SFUNC = \"f\",\n    STYPE = int\n);",
            Generate(aggregate with { ArgumentNames = [] }, ChangeNodeKind.Aggregate));
    }

    [TestMethod]
    public void AnOrderedSetAggregatesDirectAndOrderedArgumentsAreWrittenEachWithItsName()
    {
        const string sql = "CREATE AGGREGATE public.os (x int, y int ORDER BY z int, w text) (SFUNC = f, STYPE = internal);";

        Assert.AreEqual(
            "CREATE AGGREGATE \"public\".\"os\" (\"x\" int, \"y\" int ORDER BY \"z\" int, \"w\" text) (\n    SFUNC = \"f\",\n    STYPE = internal\n);",
            CreateSql(sql, Build(sql).Aggregates.Keys.Single()));
    }

    [TestMethod]
    public void AnOrderedSetAggregateWithNoDirectArgumentStartsWithOrderBy()
    {
        // As the model of mode() WITHIN GROUP (ORDER BY ...) is: an ordered-set aggregate whose arguments are all ordered.
        var aggregate = Build("CREATE AGGREGATE public.os2 (z int, w text) (SFUNC = f, STYPE = internal);").Aggregates.Values.Single() with { DirectArgumentCount = 0 };

        Assert.AreEqual(
            "CREATE AGGREGATE \"public\".\"os2\" (ORDER BY \"z\" int, \"w\" text) (\n    SFUNC = \"f\",\n    STYPE = internal\n);",
            Generate(aggregate, ChangeNodeKind.Aggregate));
    }

    [TestMethod]
    public void AHypotheticalSetAggregatesAnyIsQuotedAndRepeatedAfterOrderBy()
    {
        const string sql = "CREATE AGGREGATE public.hy (VARIADIC \"any\" ORDER BY VARIADIC \"any\") (SFUNC = f, STYPE = internal, HYPOTHETICAL);";

        Assert.AreEqual(
            "CREATE AGGREGATE \"public\".\"hy\" (VARIADIC \"any\" ORDER BY VARIADIC \"any\") (\n    SFUNC = \"f\",\n    STYPE = internal,\n    HYPOTHETICAL\n);",
            CreateSql(sql, Build(sql).Aggregates.Keys.Single()));
    }

    [TestMethod]
    public void AnAggregateWithoutItsStateFunctionOrStateTypeIsRefused()
    {
        var aggregate = Build("CREATE AGGREGATE public.na (int) (SFUNC = f, STYPE = int);").Aggregates.Values.Single();

        Assert.IsTrue(IsRefused(aggregate with { Options = new Dictionary<string, string> { ["stype"] = "int" } }, ChangeNodeKind.Aggregate));
        Assert.IsTrue(IsRefused(aggregate with { Options = new Dictionary<string, string> { ["sfunc"] = "f" } }, ChangeNodeKind.Aggregate));
        Assert.IsFalse(IsRefused(aggregate, ChangeNodeKind.Aggregate));
    }

    [TestMethod]
    public void APolicyForOneRoleNamesItAndOneWithoutUsingHasNoUsingClause()
    {
        const string sql = "CREATE TABLE public.t (a int);\nCREATE POLICY p1 ON public.t TO app;\nCREATE POLICY p2 ON public.t TO public, app WITH CHECK (a > 0);";

        Assert.AreEqual("CREATE POLICY \"p1\" ON \"public\".\"t\" TO \"app\";", CreateSql(sql, "policy:public.t.p1"));
        Assert.AreEqual("CREATE POLICY \"p2\" ON \"public\".\"t\" TO PUBLIC, \"app\" WITH CHECK (a > 0);", CreateSql(sql, "policy:public.t.p2"));
    }

    [TestMethod]
    public void AnEventTriggerWithoutItsEventOrItsFunctionIsRefused()
    {
        var trigger = Build("CREATE FUNCTION public.f() RETURNS event_trigger LANGUAGE plpgsql AS $$BEGIN END$$;\nCREATE EVENT TRIGGER et ON ddl_command_start EXECUTE FUNCTION public.f();")
            .EventTriggers.Values.Single();

        Assert.IsTrue(IsRefused(trigger with { EventName = null }, ChangeNodeKind.EventTrigger));
        Assert.IsTrue(IsRefused(trigger with { FunctionName = " " }, ChangeNodeKind.EventTrigger));
        Assert.IsFalse(IsRefused(trigger, ChangeNodeKind.EventTrigger));
    }

    [TestMethod]
    public void ARuleWithoutItsDefinitionIsRefused()
    {
        var rule = Build("CREATE TABLE public.t (id int);\nCREATE RULE r AS ON INSERT TO public.t DO ALSO NOTIFY t;").Rules.Values.Single();

        Assert.IsTrue(IsRefused(rule with { RawDefinition = " " }, ChangeNodeKind.Rule));
        Assert.IsFalse(IsRefused(rule, ChangeNodeKind.Rule));
    }

    [TestMethod]
    public void AnObjectOfAKindPublishCannotCreateIsRefused()
    {
        var column = Build("CREATE TABLE public.t (a int);").Tables["public.t"].Columns.Single();

        Assert.IsTrue(IsRefused(column, ChangeNodeKind.Table));
    }

    [TestMethod]
    public void AnAggregateWithoutASchemaIsNamedAlone()
    {
        var aggregate = Build("CREATE AGGREGATE public.na (int) (SFUNC = f, STYPE = int);").Aggregates.Values.Single();

        Assert.AreEqual("CREATE AGGREGATE \"na\" (int) (\n    SFUNC = \"f\",\n    STYPE = int\n);", Generate(aggregate with { SchemaName = null }, ChangeNodeKind.Aggregate));
    }
}

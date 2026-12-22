// G-459 (package P1)
using Hkmast.Diff;
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.CreateSqlSupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-459: the <c>CREATE FUNCTION</c>, <c>CREATE PROCEDURE</c> and <c>CREATE TRIGGER</c> <c>publish</c> writes, found by mutation testing: <c>STRICT</c>, a body's dollar quote
/// when the body holds the usual ones, a routine known without its signature or language (a model made in code), one without its body refused, and a trigger built from
/// its parts when its statement was not read.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RoutineAndTriggerCreateSqlDeployTests
{
    [TestMethod]
    public void AStrictFunctionWhoseBodyHoldsTheUsualDollarQuotesGetsTheNextFreeOne()
    {
        const string sql = "CREATE FUNCTION public.f(a int) RETURNS int LANGUAGE sql STRICT AS 'select ''$$'' || ''$body1$''';";

        Assert.AreEqual(
            "CREATE OR REPLACE FUNCTION \"public\".\"f\"(a int)\nRETURNS int\nLANGUAGE sql\nSTRICT\nAS $body2$select '$$' || '$body1$'$body2$;",
            CreateSql(sql, "public.f(int4)"));
    }

    [TestMethod]
    public void ARoutineWithoutItsBodyIsRefused()
    {
        var model = Build("CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'select 1';\nCREATE PROCEDURE public.p() LANGUAGE sql AS 'select 1';");

        Assert.IsTrue(IsRefused(model.Functions.Values.Single() with { RawBody = null }, ChangeNodeKind.Function));
        Assert.IsTrue(IsRefused(model.Procedures.Values.Single() with { RawBody = null }, ChangeNodeKind.Procedure));
        Assert.IsFalse(IsRefused(model.Functions.Values.Single(), ChangeNodeKind.Function));
        Assert.IsFalse(IsRefused(model.Procedures.Values.Single(), ChangeNodeKind.Procedure));
    }

    [TestMethod]
    public void ARoutineKnownWithoutItsSignatureOrLanguageHasNoParametersAndIsSql()
    {
        var model = Build("CREATE FUNCTION public.f() RETURNS int LANGUAGE plpgsql AS 'begin return 1; end';\nCREATE PROCEDURE public.p() LANGUAGE plpgsql AS 'begin null; end';");

        Assert.AreEqual(
            "CREATE OR REPLACE FUNCTION \"public\".\"f\"()\nLANGUAGE sql\nAS $$begin return 1; end$$;",
            Generate(model.Functions.Values.Single() with { Signature = null, Language = null }, ChangeNodeKind.Function));
        Assert.AreEqual(
            "CREATE OR REPLACE PROCEDURE \"public\".\"p\"()\nLANGUAGE plpgsql\nAS $$begin null; end$$;",
            Generate(model.Procedures.Values.Single() with { Signature = null }, ChangeNodeKind.Procedure));
    }

    [TestMethod]
    public void ATriggerStatementReadWithItsSemicolonIsNotGivenASecond()
    {
        var trigger = Trigger() with { RawStatement = "CREATE TRIGGER tr AFTER INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();  " };

        Assert.AreEqual("CREATE TRIGGER tr AFTER INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();", Generate(trigger, ChangeNodeKind.Trigger));
    }

    [TestMethod]
    public void ATriggerWithoutItsStatementIsBuiltFromItsParts()
    {
        Assert.AreEqual(
            "CREATE TRIGGER \"tr\"\nBEFORE INSERT OR UPDATE ON \"public\".\"t\"\nFOR EACH ROW\nEXECUTE FUNCTION public.f();",
            Generate(Trigger() with { Timing = "BEFORE", Events = ["INSERT", "UPDATE"], IsRowLevel = true }, ChangeNodeKind.Trigger));
        Assert.AreEqual(
            "CREATE TRIGGER \"tr\"\nAFTER DELETE ON \"public\".\"t\"\nFOR EACH STATEMENT\nEXECUTE FUNCTION public.f();",
            Generate(Trigger() with { Events = ["DELETE"] }, ChangeNodeKind.Trigger));
    }

    [TestMethod]
    public void ATriggerBuiltFromItsPartsThatStatesNoEventFiresOnInsertAfterEachStatement()
    {
        Assert.AreEqual("CREATE TRIGGER \"tr\"\nAFTER INSERT ON \"public\".\"t\"\nFOR EACH STATEMENT\nEXECUTE FUNCTION public.f();", Generate(Trigger(), ChangeNodeKind.Trigger));
    }

    [TestMethod]
    public void ATriggerWithoutItsStatementAndWithoutItsFunctionOrTableIsRefused()
    {
        Assert.IsTrue(IsRefused(Trigger() with { FunctionName = null }, ChangeNodeKind.Trigger));
        Assert.IsTrue(IsRefused(Trigger() with { FunctionName = " " }, ChangeNodeKind.Trigger));
        Assert.IsTrue(IsRefused(Trigger() with { TableName = null }, ChangeNodeKind.Trigger));
        Assert.IsTrue(IsRefused(Trigger() with { TableName = "" }, ChangeNodeKind.Trigger));
        Assert.IsFalse(IsRefused(Trigger(), ChangeNodeKind.Trigger));
    }

    private static TriggerDefinition Trigger() => new("public.t.tr", "tr", "public", "t") { FunctionName = "public.f" };
}

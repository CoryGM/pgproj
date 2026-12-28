// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): the comparison forms <see cref="RoutineSignatureComparison"/> and <see cref="RoutineTypeNames"/> give a routine's signature (G-65, G-66,
/// G-197, G-205, G-211), which decide whether <c>diff</c> sees a change: each parameter's entry, the result of a procedure, the attributes of a C function, a
/// support function, and transforms, and what a routine with no signature compares as.
/// </summary>
[TestClass]
public sealed class RoutineSignatureComparisonTests
{
    private static readonly DatabaseModel Model = new SemanticPipeline().Execute([new PgQueryParser().Parse("""
        CREATE FUNCTION public.f(a int, OUT b int, INOUT c text DEFAULT 'x', int) LANGUAGE sql AS 'SELECT 1, 2';
        CREATE PROCEDURE public.p(a int) LANGUAGE sql AS 'SELECT 1';
        CREATE FUNCTION public.cf(int) RETURNS int LANGUAGE c COST 1 AS 'lib', 'sym';
        CREATE FUNCTION public.sup(int) RETURNS int LANGUAGE sql SUPPORT my_support AS 'SELECT 1';
        CREATE FUNCTION public.sup2(int) RETURNS int LANGUAGE sql SUPPORT public.my_support AS 'SELECT 1';
        CREATE FUNCTION public.tr(int) RETURNS int LANGUAGE plpgsql TRANSFORM FOR TYPE text, FOR TYPE int AS $$ BEGIN RETURN 1; END $$;
        CREATE FUNCTION public.inf(int) RETURNS int LANGUAGE internal COST 1 AS 'int4abs';
        CREATE FUNCTION public.w(int) RETURNS int WINDOW LANGUAGE internal AS 'window_rank';
        """)]);

    private static RoutineSignature? Function(string key) => Model.Functions[key].Signature;

    [TestMethod]
    public void EachParameterIsItsModeNameTypeAndDefault()
        => CollectionAssert.AreEqual(
            new[] { "IN a int4", "OUT b int4", "INOUT c text DEFAULT 'x'", "IN  int4" },
            RoutineSignatureComparison.Parameters(Function("public.f(int4,text,int4)")).ToArray());

    [TestMethod]
    public void AParameterWithNoModeIsAnInParameter()
    {
        var signature = Model.Procedures["public.p(int4)"].Signature!;
        var withoutMode = signature with { Parameters = [signature.Parameters.Single() with { Mode = null }] };

        CollectionAssert.AreEqual(new[] { "IN a int4" }, RoutineSignatureComparison.Parameters(withoutMode).ToArray());
    }

    [TestMethod]
    public void NoSignatureComparesAsNothing()
    {
        Assert.IsEmpty(RoutineSignatureComparison.Parameters(null));
        Assert.AreEqual(string.Empty, RoutineSignatureComparison.Result(null));
        Assert.AreEqual(string.Empty, RoutineSignatureComparison.Attributes(null));
        Assert.IsFalse(RoutineSignatureComparison.IsWindow(null));
    }

    [TestMethod]
    public void AProcedureHasNoResultAndAFunctionWithSeveralOutputsReturnsRecord()
    {
        Assert.AreEqual(string.Empty, RoutineSignatureComparison.Result(Model.Procedures["public.p(int4)"].Signature));
        Assert.AreEqual("record", RoutineSignatureComparison.Result(Function("public.f(int4,text,int4)")));
    }

    [TestMethod]
    public void ACFunctionsCostOfOneIsItsDefaultAndItsLinkSymbolIsCompared()
        => Assert.AreEqual("VOLATILE SYMBOL sym", RoutineSignatureComparison.Attributes(Function("public.cf(int4)")));

    [TestMethod]
    public void AnInternalFunctionsCostOfOneIsItsDefault()
        => Assert.AreEqual("VOLATILE", RoutineSignatureComparison.Attributes(Function("public.inf(int4)")));

    [TestMethod]
    public void ASupportFunctionIsComparedWithoutAPublicSchema()
    {
        Assert.AreEqual("VOLATILE SUPPORT my_support", RoutineSignatureComparison.Attributes(Function("public.sup(int4)")));
        Assert.AreEqual("VOLATILE SUPPORT my_support", RoutineSignatureComparison.Attributes(Function("public.sup2(int4)")));
    }

    [TestMethod]
    public void TransformsAreComparedAsASortedSet()
        => Assert.AreEqual("VOLATILE TRANSFORM int4,text", RoutineSignatureComparison.Attributes(Function("public.tr(int4)")));

    [TestMethod]
    public void OnlyAWindowFunctionIsAWindowFunction()
    {
        Assert.IsTrue(RoutineSignatureComparison.IsWindow(Function("public.w(int4)")));
        Assert.IsFalse(RoutineSignatureComparison.IsWindow(Function("public.cf(int4)")));
    }

    [TestMethod]
    public void AMissingTypeIsText()
        => Assert.AreEqual("text", RoutineTypeNames.Canonicalize(null));
}

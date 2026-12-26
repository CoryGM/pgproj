using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>G-484: two cycles that share an object are each explained; the first was explained twice and the other never.</summary>
[TestClass]
public sealed class SharedCycleExplanationTests
{
    [TestMethod]
    public void EachCycleThroughASharedFunctionIsExplainedOnce()
    {
        // Act: f calls g and h, and each of them calls f.
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("""
            CREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT public.g() + public.h(); END;
            CREATE FUNCTION public.g() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT public.f(); END;
            CREATE FUNCTION public.h() RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT public.f(); END;
            """)]);

        // Assert
        CollectionAssert.AreEquivalent(
            new[]
            {
                "Dependency cycle explanation: Function public.f -> Function public.g -> Function public.f.",
                "Dependency cycle explanation: Function public.f -> Function public.h -> Function public.f.",
            },
            model.Diagnostics.Where(static diagnostic => diagnostic.Source == "SemanticCycleExplanationPass").Select(static diagnostic => diagnostic.Message.Split('\n')[0].Trim()).ToArray());
    }
}

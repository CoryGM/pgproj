using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-468: a child's <c>COMMENT ON COLUMN</c> on a column it only inherits was dropped without a word, so it was never compared or deployed. PostgreSQL keeps a
/// comment per table, so the child's is its own.
/// </summary>
[TestClass]
public sealed class InheritedColumnCommentDeployTests
{
    private const string Tables = "CREATE TABLE public.p (id int, x int); CREATE TABLE public.k (z int) INHERITS (public.p); ";

    [TestMethod]
    public void AChildsCommentOnAnInheritedColumnIsDeployedWithTheChild()
    {
        var script = Script(string.Empty, Tables + "COMMENT ON COLUMN public.k.x IS 'new';");

        Assert.Contains("COMMENT ON COLUMN \"public\".\"k\".\"x\" IS 'new';", script, StringComparison.Ordinal);
        Assert.DoesNotContain("COMMENT ON COLUMN \"public\".\"p\".\"x\"", script, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow("COMMENT ON COLUMN public.k.x IS 'old';", "COMMENT ON COLUMN public.k.x IS 'new';", "IS 'new';")]
    [DataRow("", "COMMENT ON COLUMN public.k.x IS 'new';", "IS 'new';")]
    [DataRow("COMMENT ON COLUMN public.k.x IS 'old';", "", "IS NULL;")]
    public void AChildsCommentOnAnInheritedColumnIsChanged(string before, string after, string expected)
    {
        var script = Script(Tables + before, Tables + after);

        Assert.Contains("COMMENT ON COLUMN \"public\".\"k\".\"x\" " + expected, script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void TheParentsCommentStaysTheParents()
    {
        var script = Script(Tables + "COMMENT ON COLUMN public.p.x IS 'p';", Tables + "COMMENT ON COLUMN public.p.x IS 'p'; COMMENT ON COLUMN public.k.x IS 'k';");

        Assert.Contains("COMMENT ON COLUMN \"public\".\"k\".\"x\" IS 'k';", script, StringComparison.Ordinal);
        Assert.DoesNotContain("COMMENT ON COLUMN \"public\".\"p\".\"x\"", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void APartitionsCommentOnItsParentsColumnIsItsOwn()
    {
        var script = Script(
            string.Empty,
            "CREATE TABLE public.q (id int, x int) PARTITION BY LIST (id); CREATE TABLE public.q1 PARTITION OF public.q FOR VALUES IN (1); COMMENT ON COLUMN public.q1.x IS 'q1';");

        Assert.Contains("COMMENT ON COLUMN \"public\".\"q1\".\"x\" IS 'q1';", script, StringComparison.Ordinal);
    }
}

using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-466: three objects PostgreSQL accepts that were deployed wrong. A libc collation with an empty locale lost it (42P17); an ordered-set aggregate with no
/// direct arguments became a plain aggregate; and <c>END</c> right after a quoted identifier was not seen by the statement splitter (42601).
/// </summary>
[TestClass]
public sealed class EmptyLocaleOrderedSetQuotedEndDeployTests
{
    [TestMethod]
    public void ALibcCollationWithAnEmptyLocaleKeepsIt()
    {
        var script = Script(string.Empty, "CREATE COLLATION public.c3 (provider = libc, locale = '');");

        Assert.Contains("PROVIDER = libc,\n    LC_COLLATE = '',\n    LC_CTYPE = ''\n);", script.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [TestMethod]
    public void AnOrderedSetAggregateWithNoDirectArgumentsStaysOne()
    {
        var script = Script(
            string.Empty,
            "CREATE FUNCTION public.f(int[], int, text) RETURNS int[] LANGUAGE sql AS 'SELECT $1 || $2'; "
            + "CREATE AGGREGATE public.os2 (ORDER BY z int, w text) (SFUNC = public.f, STYPE = int[]);");

        Assert.Contains("CREATE AGGREGATE \"public\".\"os2\" (ORDER BY \"z\" int, \"w\" text)", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void APlainAggregateAndAnOrderedSetOneWithNoDirectArgumentsDiffer()
    {
        const string Function = "CREATE FUNCTION public.f(int[], int, text) RETURNS int[] LANGUAGE sql AS 'SELECT $1 || $2'; ";
        var script = Script(
            Function + "CREATE AGGREGATE public.os2 (z int, w text) (SFUNC = public.f, STYPE = int[]);",
            Function + "CREATE AGGREGATE public.os2 (ORDER BY z int, w text) (SFUNC = public.f, STYPE = int[]);");

        Assert.Contains("(ORDER BY \"z\" int, \"w\" text)", script, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow("SELECT CASE WHEN true THEN \"x\"END FROM public.t")]
    [DataRow("SELECT CASE WHEN true THEN \"x\" END FROM public.t")]
    public void EndRightAfterAQuotedIdentifierClosesTheBlock(string body)
    {
        var statements = SqlStatementSplitter.Split(
            $"CREATE FUNCTION public.f() RETURNS int LANGUAGE sql BEGIN ATOMIC {body}; END;\nCOMMENT ON FUNCTION public.f() IS 'c';");

        Assert.HasCount(2, statements, string.Join("\n---\n", statements));
        Assert.StartsWith("COMMENT ON FUNCTION", statements[1].Trim(), StringComparison.Ordinal);
    }
}

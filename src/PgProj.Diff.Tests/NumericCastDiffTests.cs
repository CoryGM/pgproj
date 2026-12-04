using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-364: an integer constant cast to <c>numeric</c> was taken for the bare constant everywhere, so <c>a / 2::numeric</c> (numeric division) and <c>a / 2</c>
/// (integer division) compared the same, and the change was never deployed. The cast is left out of the comparison now only where PostgreSQL adds it itself and it
/// does not change the meaning: an integer constant that meets a numeric operand.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class NumericCastDiffTests
{
    private const string Table = "CREATE DOMAIN public.amount AS numeric(10,2); CREATE TABLE public.t (id int PRIMARY KEY, a int, x numeric, m public.amount); ";

    [TestMethod]
    [DataRow("(a / 2::numeric)", "(a / 2)")]
    [DataRow("(a * 2::numeric)", "(a * 2)")]
    [DataRow("(coalesce(a, 0::numeric))", "(coalesce(a, 0))")]
    public void AStatisticsExpressionWhoseCastChangesTheMeaningIsReported(string before, string after)
    {
        var diff = new DiffEngine().Diff(Build(Statistics(before)), Build(Statistics(after)));

        var modified = diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Statistics);
        Assert.IsTrue(modified.Details.Any(static detail => detail.PropertyName == "Expressions"), string.Join("; ", modified.Details.Select(static d => d.PropertyName)));
    }

    [TestMethod]
    public void APublicationRowFilterWhoseCastChangesTheMeaningIsReported()
    {
        var diff = new DiffEngine().Diff(Build(Publication("(a / 2::numeric) = 0")), Build(Publication("a / 2 = 0")));

        var modified = diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Publication);
        Assert.IsTrue(modified.Details.Any(static detail => detail.PropertyName == "Table:public.t:Filter"), string.Join("; ", modified.Details.Select(static d => d.PropertyName)));
    }

    [TestMethod]
    [DataRow("(x * 2)", "((x * (2)::numeric))")]
    [DataRow("(coalesce(x, 0))", "(COALESCE(x, (0)::numeric))")]
    [DataRow("(a / 2::numeric)", "(((a)::numeric / (2)::numeric))")]
    [DataRow("(m * 2)", "((m * (2)::numeric))")]
    [DataRow("(m * 2)", "(((m)::numeric * (2)::numeric))")]
    public void AStatisticsExpressionAsPostgreSqlPrintsItIsNoChange(string written, string printed)
    {
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(Build(Statistics(written)), Build(Statistics(printed)))));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(Build(Statistics(printed)), Build(Statistics(written)))));
    }

    [TestMethod]
    [DataRow("x > 0 AND x IN (1, 2)", "((x > (0)::numeric) AND (x = ANY (ARRAY[(1)::numeric, (2)::numeric])))")]
    [DataRow("x * 2 > 1", "((x * (2)::numeric) > (1)::numeric)")]
    public void APublicationRowFilterAsPostgreSqlPrintsItIsNoChange(string written, string printed)
    {
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(Build(Publication(written)), Build(Publication(printed)))));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(Build(Publication(printed)), Build(Publication(written)))));
    }

    private static string Statistics(string expression) => Table + "CREATE STATISTICS public.s ON " + expression + ", id FROM public.t;";

    private static string Publication(string filter) => Table + "CREATE PUBLICATION p FOR TABLE public.t WHERE (" + filter + ");";

    private static bool IsEmpty(ChangeSet diff)
        => diff.Added.Count + diff.Removed.Count + diff.Modified.Count == 0;

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

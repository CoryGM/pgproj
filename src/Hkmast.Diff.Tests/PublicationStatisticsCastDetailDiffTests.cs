using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: what a publication's, an extended statistics object's, and a cast's comparison reports, found by mutation testing: the publication's options in name
/// order and its schemas as a sorted list, a row filter rendered by the server on one side only compared on its text, the detail a rendered filter is reported
/// under, the statistics' columns and expressions as sorted lists, and a cast's function arguments.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PublicationStatisticsCastDetailDiffTests
{
    private const string Tables = "CREATE SCHEMA app; CREATE TABLE app.t (a int, b int, c int); CREATE SCHEMA s1; CREATE SCHEMA s2; CREATE SCHEMA s3; ";

    [TestMethod]
    public void APublicationsChangedOptionsAreReportedInNameOrder()
    {
        var changes = Diff(
            Build(Tables + "CREATE PUBLICATION p FOR TABLE app.t WITH (publish = 'insert', publish_via_partition_root = false);"),
            Build(Tables + "CREATE PUBLICATION p FOR TABLE app.t WITH (publish = 'update', publish_via_partition_root = true);"));

        CollectionAssert.AreEqual(
            new[] { "Option:publish", "Option:publish_via_partition_root" },
            changes.Modified.Single().Details.Select(static detail => detail.PropertyName).ToArray());
    }

    [TestMethod]
    public void APublicationsSchemasAreShownSortedAndCommaSeparated()
    {
        var detail = SingleDetail(
            Build(Tables + "CREATE PUBLICATION p FOR TABLES IN SCHEMA s2, s1;"),
            Build(Tables + "CREATE PUBLICATION p FOR TABLES IN SCHEMA s3, s1;"));

        Assert.AreEqual(nameof(PublicationDefinition.Schemas), detail.PropertyName);
        Assert.AreEqual("s1,s2", detail.OldValue?.ToString());
        Assert.AreEqual("s1,s3", detail.NewValue?.ToString());
    }

    [TestMethod]
    [DataRow(true, DisplayName = "the live side rendered")]
    [DataRow(false, DisplayName = "the project rendered")]
    public void ARowFilterRenderedOnOneSideOnlyIsComparedOnItsText(bool liveRendered)
    {
        const string sql = Tables + "CREATE PUBLICATION p FOR TABLE app.t WHERE (a > 0);";
        var rendered = WithFilterRendering(Build(sql), "(a > 0)");
        var plain = Build(sql);

        Assert.IsTrue(IsEmpty(liveRendered ? Diff(rendered, plain) : Diff(plain, rendered)));
    }

    [TestMethod]
    public void TwoRenderedFiltersThatDifferAreReportedUnderTheTablesFilter()
    {
        const string sql = Tables + "CREATE PUBLICATION p FOR TABLE app.t WHERE (a > 0);";

        var detail = SingleDetail(WithFilterRendering(Build(sql), "(a > 0)"), WithFilterRendering(Build(sql), "(a > 1)"));

        StringAssert.StartsWith(detail.PropertyName, "Table:");
        StringAssert.EndsWith(detail.PropertyName, ":Filter");
        StringAssert.Contains(detail.PropertyName, "app.t");
    }

    [TestMethod]
    public void TheStatisticsColumnsAreShownSortedAndCommaSeparated()
    {
        var detail = SingleDetail(
            Build(Tables + "CREATE STATISTICS app.s ON b, a FROM app.t;"),
            Build(Tables + "CREATE STATISTICS app.s ON c, a FROM app.t;"));

        Assert.AreEqual("Columns", detail.PropertyName);
        Assert.AreEqual("a, b", detail.OldValue?.ToString());
        Assert.AreEqual("a, c", detail.NewValue?.ToString());
    }

    [TestMethod]
    public void TheStatisticsExpressionsWithoutARenderingAreShownSortedAndCommaSeparated()
    {
        var live = Build(Tables + "CREATE STATISTICS app.s ON (b + 1), (a + 1) FROM app.t;");
        var project = Build(Tables + "CREATE STATISTICS app.s ON (c + 1), (a + 1) FROM app.t;");

        var detail = SingleDetail(live, project);

        Assert.AreEqual("Expressions", detail.PropertyName);
        Assert.AreEqual(Sorted(live), detail.OldValue?.ToString());
        Assert.AreEqual(Sorted(project), detail.NewValue?.ToString());
        StringAssert.Contains(detail.OldValue?.ToString(), ", ");
        Assert.AreNotEqual(detail.OldValue?.ToString(), detail.NewValue?.ToString());

        static string Sorted(DatabaseModel model)
            => string.Join(", ", model.Statistics.Values.Single().Elements.Select(static element => element.NormalizedExpression ?? element.RawExpression ?? string.Empty).Order(StringComparer.Ordinal));
    }

    [TestMethod]
    public void AStatisticsExpressionWithoutAComparisonFormIsComparedAsWritten()
    {
        var live = WithoutComparisonForm(Build(Tables + "CREATE STATISTICS app.s ON (a + 1), (b + 1) FROM app.t;"));
        var project = WithoutComparisonForm(Build(Tables + "CREATE STATISTICS app.s ON (a + 1), (c + 1) FROM app.t;"));

        var detail = SingleDetail(live, project);

        Assert.AreEqual("Expressions", detail.PropertyName);
        Assert.AreEqual(Raw(live), detail.OldValue?.ToString());
        Assert.AreEqual(Raw(project), detail.NewValue?.ToString());

        static DatabaseModel WithoutComparisonForm(DatabaseModel model)
        {
            model.Statistics = model.Statistics.ToDictionary(
                static entry => entry.Key,
                static entry => entry.Value with { Elements = [.. entry.Value.Elements.Select(static element => element with { NormalizedExpression = null })] },
                SqlIdentifiers.NameComparer);
            return model;
        }

        static string Raw(DatabaseModel model)
            => string.Join(", ", model.Statistics.Values.Single().Elements.Select(static element => element.RawExpression!).Order(StringComparer.Ordinal));
    }

    [TestMethod]
    public void TheStatisticsRenderedExpressionsAreShownSortedAndCommaSeparated()
    {
        const string sql = Tables + "CREATE STATISTICS app.s ON (b + 1), (a + 1) FROM app.t;";
        var live = WithStatisticsRendering(Build(sql), ["(b + 1)", "(a + 1)"]);
        var project = WithStatisticsRendering(Build(sql), ["(c + 1)", "(a + 1)"]);

        var detail = SingleDetail(live, project);

        Assert.AreEqual("Expressions", detail.PropertyName);
        Assert.AreEqual("(a + 1), (b + 1)", detail.OldValue?.ToString());
        Assert.AreEqual("(a + 1), (c + 1)", detail.NewValue?.ToString());
    }

    [TestMethod]
    public void ACastsFunctionArgumentsAloneAreAChange()
    {
        const string setup = "CREATE TYPE public.mood AS ENUM ('a', 'b'); "
            + "CREATE FUNCTION public.t2m(text) RETURNS public.mood LANGUAGE sql AS $$ SELECT $1::public.mood $$; "
            + "CREATE FUNCTION public.t2m(text, integer) RETURNS public.mood LANGUAGE sql AS $$ SELECT $1::public.mood $$; ";

        var detail = SingleDetail(
            Build(setup + "CREATE CAST (text AS public.mood) WITH FUNCTION public.t2m(text);"),
            Build(setup + "CREATE CAST (text AS public.mood) WITH FUNCTION public.t2m(text, integer);"));

        Assert.AreEqual(nameof(CastDefinition.FunctionArguments), detail.PropertyName);
    }

    [TestMethod]
    public void TheArgumentsOfAFunctionWrittenWithoutThemThatTheProjectDoesNotDeclareAreNotCompared()
    {
        const string setup = "CREATE EXTENSION x; CREATE TYPE public.mood AS ENUM ('a', 'b'); ";
        var live = Build(setup + "CREATE CAST (text AS public.mood) WITH FUNCTION public.t2m(text);");

        // G-504: which types they are is not known; the function's name still counts.
        Assert.IsEmpty(Diff(live, Build(setup + "CREATE CAST (text AS public.mood) WITH FUNCTION public.t2m;")).Modified);
        Assert.IsEmpty(Diff(Build(setup + "CREATE CAST (text AS public.mood) WITH FUNCTION public.t2m;"), live).Modified);
        Assert.AreEqual(nameof(CastDefinition.FunctionName), SingleDetail(live, Build(setup + "CREATE CAST (text AS public.mood) WITH FUNCTION public.other;")).PropertyName);
    }

    private static DatabaseModel WithFilterRendering(DatabaseModel model, string rendering)
    {
        model.Publications = model.Publications.ToDictionary(
            static entry => entry.Key,
            entry => entry.Value with { Tables = [.. entry.Value.Tables.Select(table => table with { ServerRenderedFilter = rendering })] },
            SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel WithStatisticsRendering(DatabaseModel model, IReadOnlyList<string> rendering)
    {
        model.Statistics = model.Statistics.ToDictionary(static entry => entry.Key, entry => entry.Value with { ServerRenderedExpressions = rendering }, SqlIdentifiers.NameComparer);
        return model;
    }

    private static ModificationDetail SingleDetail(DatabaseModel live, DatabaseModel project)
    {
        var changes = Diff(live, project);
        Assert.IsEmpty(changes.Added);
        Assert.IsEmpty(changes.Removed);
        var details = changes.Modified.Single().Details;
        Assert.HasCount(1, details, string.Join(", ", details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}")));
        return details[0];
    }

    private static ChangeSet Diff(DatabaseModel live, DatabaseModel project) => new DiffEngine().Diff(live, project);

    private static bool IsEmpty(ChangeSet changes) => changes.Added.Count == 0 && changes.Removed.Count == 0 && changes.Modified.Count == 0;

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

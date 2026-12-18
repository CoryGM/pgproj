using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: what an aggregate's, a text search dictionary's, and a text search configuration's comparison reports, found by mutation testing: an aggregate that
/// becomes ordered-set, a sort operator and a function compared without the default schema while an initial value is compared as written, the options' details
/// in name order, a token type mapping the project removes, and a copy's dropped mapping read as no dictionaries.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AggregateAndTextSearchDetailDiffTests
{
    private const string Head = "CREATE FUNCTION public.step(s integer, x integer) RETURNS integer LANGUAGE sql AS $$ SELECT s $$; "
        + "CREATE FUNCTION public.step3(s integer, x integer, y integer) RETURNS integer LANGUAGE sql AS $$ SELECT s $$; "
        + "CREATE FUNCTION public.tstep(s text, x integer) RETURNS text LANGUAGE sql AS $$ SELECT s $$; ";

    [TestMethod]
    public void AnAggregateThatBecomesOrderedSetIsAChange()
    {
        var changes = Diff(
            Build(Head + "CREATE AGGREGATE public.a (integer, integer) (SFUNC = public.step3, STYPE = integer);"),
            Build(Head + "CREATE AGGREGATE public.a (integer ORDER BY integer) (SFUNC = public.step3, STYPE = integer);"));

        Assert.IsTrue(
            changes.Modified.Any(static change => change.Details.Any(static detail => detail.PropertyName == nameof(AggregateDefinition.DirectArgumentCount)))
                || changes.Added.Count + changes.Removed.Count > 0,
            Describe(changes));
    }

    [TestMethod]
    public void ASortOperatorNamedInTheDefaultSchemaIsTheSameOperator()
    {
        const string aggregate = "CREATE AGGREGATE public.a (integer) (SFUNC = public.step, STYPE = integer, SORTOP = {0});";

        Assert.IsTrue(IsEmpty(Diff(
            Build(Head + string.Format(System.Globalization.CultureInfo.InvariantCulture, aggregate, ">")),
            Build(Head + string.Format(System.Globalization.CultureInfo.InvariantCulture, aggregate, "OPERATOR(pg_catalog.>)")))));
    }

    [TestMethod]
    [DataRow("\"public\".step")]
    [DataRow("\"pg_catalog\".step")]
    public void AFunctionNamedInADefaultSchemaWrittenQuotedIsTheSameFunction(string function)
    {
        Assert.IsTrue(IsEmpty(Diff(
            Build(Head + "CREATE AGGREGATE public.a (integer) (SFUNC = step, STYPE = integer);"),
            Build(Head + "CREATE AGGREGATE public.a (integer) (SFUNC = " + function + ", STYPE = integer);"))));
    }

    [TestMethod]
    [DataRow("public.x", "x")]
    [DataRow("x", "public.x")]
    public void AnInitialValueIsComparedAsWrittenEvenWhenItLooksQualified(string live, string project)
    {
        var detail = SingleDetail(
            Build(Head + "CREATE AGGREGATE public.a (integer) (SFUNC = public.tstep, STYPE = text, INITCOND = '" + live + "');"),
            Build(Head + "CREATE AGGREGATE public.a (integer) (SFUNC = public.tstep, STYPE = text, INITCOND = '" + project + "');"));

        Assert.AreEqual("Option:initcond", detail.PropertyName);
    }

    [TestMethod]
    public void AnAggregatesChangedOptionsAreReportedInNameOrder()
    {
        var changes = Diff(
            Build(Head + "CREATE AGGREGATE public.a (integer) (SFUNC = public.tstep, STYPE = text, INITCOND = 'x', PARALLEL = SAFE);"),
            Build(Head + "CREATE AGGREGATE public.a (integer) (SFUNC = public.tstep, STYPE = text, INITCOND = 'y', PARALLEL = RESTRICTED);"));

        CollectionAssert.AreEqual(
            new[] { "Option:initcond", "Option:parallel" },
            changes.Modified.Single().Details.Select(static detail => detail.PropertyName).ToArray());
    }

    [TestMethod]
    public void ADictionarysChangedOptionsAreReportedInNameOrder()
    {
        var changes = Diff(
            Build("CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = snowball, Language = english, StopWords = english);"),
            Build("CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = snowball, Language = russian, StopWords = russian);"));

        CollectionAssert.AreEqual(
            new[] { "Option:language", "Option:stopwords" },
            changes.Modified.Single().Details.Select(static detail => detail.PropertyName).ToArray(),
            Describe(changes));
    }

    [TestMethod]
    public void AMappingTheProjectNoLongerHasIsAChange()
    {
        var detail = SingleDetail(
            Build(Configuration("ALTER TEXT SEARCH CONFIGURATION public.cfg ADD MAPPING FOR word, asciiword WITH simple;")),
            Build(Configuration("ALTER TEXT SEARCH CONFIGURATION public.cfg ADD MAPPING FOR word WITH simple;")));

        Assert.AreEqual("Mapping:asciiword", detail.PropertyName);
        Assert.AreEqual("simple", detail.OldValue?.ToString());
        Assert.AreEqual("(none)", detail.NewValue?.ToString());
    }

    [TestMethod]
    public void AConfigurationsChangedMappingsAreReportedInTokenOrderWithTheirDictionaries()
    {
        var changes = Diff(
            Build(Configuration("ALTER TEXT SEARCH CONFIGURATION public.cfg ADD MAPPING FOR word, asciiword WITH simple;")),
            Build(Configuration("ALTER TEXT SEARCH CONFIGURATION public.cfg ADD MAPPING FOR word, asciiword WITH public.d, simple;")));

        var details = changes.Modified.Single().Details;
        CollectionAssert.AreEqual(new[] { "Mapping:asciiword", "Mapping:word" }, details.Select(static detail => detail.PropertyName).ToArray(), Describe(changes));
        Assert.AreEqual("simple", details[0].OldValue?.ToString());
        StringAssert.Contains(details[0].NewValue?.ToString(), ", ");
    }

    [TestMethod]
    public void ACopysDroppedMappingIsTheSameAsNoMapping()
    {
        var live = Build("CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple); CREATE TEXT SEARCH CONFIGURATION public.cfg (PARSER = \"default\");");
        var project = Build("CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple); CREATE TEXT SEARCH CONFIGURATION public.cfg (COPY = pg_catalog.english); "
            + "ALTER TEXT SEARCH CONFIGURATION public.cfg DROP MAPPING FOR email;");

        Assert.IsFalse(
            Diff(live, project).Modified.SelectMany(static change => change.Details).Any(static detail => detail.PropertyName == "Mapping:email"),
            Describe(Diff(live, project)));
    }

    private static string Configuration(string mappings)
        => "CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple); CREATE TEXT SEARCH CONFIGURATION public.cfg (PARSER = \"default\"); " + mappings;

    private static ModificationDetail SingleDetail(DatabaseModel live, DatabaseModel project)
    {
        var changes = Diff(live, project);
        Assert.IsEmpty(changes.Added, Describe(changes));
        Assert.IsEmpty(changes.Removed, Describe(changes));
        return changes.Modified.Single().Details.Single();
    }

    private static string Describe(ChangeSet changes)
        => string.Join("\n", changes.Modified.Select(static change => $"~ {change.NodeKind} {change.NodeId}: {string.Join("; ", change.Details.Select(static detail => $"{detail.PropertyName} {detail.OldValue} -> {detail.NewValue}"))}")
            .Concat(changes.Added.Select(static change => $"+ {change.NodeKind} {change.NodeId}"))
            .Concat(changes.Removed.Select(static change => $"- {change.NodeKind} {change.NodeId}")));

    private static ChangeSet Diff(DatabaseModel live, DatabaseModel project) => new DiffEngine().Diff(live, project);

    private static bool IsEmpty(ChangeSet changes) => changes.Added.Count == 0 && changes.Removed.Count == 0 && changes.Modified.Count == 0;

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-428: a comment on an aggregate, by <c>COMMENT ON AGGREGATE</c> or by <c>COMMENT ON FUNCTION</c>, is the aggregate's, found as PostgreSQL finds it. Before, both were
/// warned about and ignored. Each PostgreSQL behaviour named here was checked on PostgreSQL 18.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class AggregateCommentDeclarationTests
{
    private const string Aggregates = """
        create function public.s(a integer, b integer) returns integer language sql as $$ select a + b $$;
        create aggregate public.ag(integer) (sfunc = public.s, stype = integer);
        create aggregate public.cnt(*) (sfunc = int8inc, stype = int8, initcond = '0');
        create aggregate public.pct(float8 order by float8) (sfunc = ordered_set_transition, stype = internal, finalfunc = percentile_disc_final, finalfunc_extra);

        """;

    [TestMethod]
    [DataRow("comment on aggregate public.ag(integer) is 'the ag';")]
    [DataRow("comment on aggregate public.ag(int4) is 'the ag';")]
    [DataRow("comment on aggregate ag(variadic integer) is 'the ag';")]
    [DataRow("comment on function public.ag(integer) is 'the ag';")]
    [DataRow("comment on function public.ag is 'the ag';")]
    public void ACommentOnAnAggregateIsTheAggregates(string comment)
    {
        var model = Build(Aggregates + comment);

        Assert.AreEqual("the ag", Aggregate(model, "ag").Comment);
        AssertNoWarnings(model);
    }

    [TestMethod]
    [DataRow("comment on aggregate public.cnt(*) is 'counted';")]
    [DataRow("comment on function public.cnt() is 'counted';")]
    public void AStarIsTheAggregateWithNoArguments(string comment)
    {
        var model = Build(Aggregates + comment);

        Assert.AreEqual("counted", Aggregate(model, "cnt").Comment);
        AssertNoWarnings(model);
    }

    [TestMethod]
    [DataRow("comment on aggregate public.pct(float8 order by float8) is 'ordered';")]
    [DataRow("comment on aggregate public.pct(float8, float8) is 'ordered';")]
    [DataRow("comment on function public.pct(double precision, double precision) is 'ordered';")]
    public void AnOrderedSetAggregateIsFoundByItsTypesFlattened(string comment)
    {
        var model = Build(Aggregates + comment);

        Assert.AreEqual("ordered", Aggregate(model, "pct").Comment);
        AssertNoWarnings(model);
    }

    [TestMethod]
    public void ArgumentTypesNoAggregateHasCommentNothing()
    {
        // PostgreSQL: aggregate public.ag(text) does not exist; and pct(ORDER BY float8): aggregate public.pct(double precision) does not exist.
        var model = Build(Aggregates + "comment on aggregate public.ag(text) is 'x'; comment on aggregate public.pct(order by float8) is 'y';");

        Assert.IsNull(Aggregate(model, "ag").Comment);
        Assert.IsNull(Aggregate(model, "pct").Comment);
        AssertWarning(model, "COMMENT ON AGGREGATE public.ag(text): the project does not declare it");
    }

    [TestMethod]
    public void OnAggregateNamingAFunctionIsAnError()
    {
        // PostgreSQL: function public.s(integer, integer) is not an aggregate.
        var model = Build(Aggregates + "comment on aggregate public.s(integer, integer) is 'x';");

        Assert.IsNull(model.Functions.Values.Single(static function => function.Name == "s").Comment);
        AssertError(model, "is not an aggregate");
        AssertError(model, "Write COMMENT ON FUNCTION");
    }

    [TestMethod]
    public void OnProcedureNamingAnAggregateIsAnError()
    {
        // PostgreSQL: public.ag(integer) is not a procedure.
        var model = Build(Aggregates + "comment on procedure public.ag(integer) is 'x';");

        Assert.IsNull(Aggregate(model, "ag").Comment);
        AssertError(model, "is not a procedure");
    }

    [TestMethod]
    public void ACommentInAnEarlierFileReachesItsAggregate()
    {
        var parser = new PgQueryParser();
        var model = new SemanticPipeline().Execute(
        [
            parser.Parse("comment on aggregate public.ag(integer) is 'from the first file';"),
            parser.Parse(Aggregates),
        ]);

        Assert.AreEqual("from the first file", Aggregate(model, "ag").Comment);
        AssertNoWarnings(model);
    }

    [TestMethod]
    public void IsNullLeavesNoComment()
    {
        var model = Build(Aggregates + "comment on aggregate public.ag(integer) is 'x'; comment on aggregate public.ag(integer) is null;");

        Assert.IsNull(Aggregate(model, "ag").Comment);
    }

    private static AggregateDefinition Aggregate(DatabaseModel model, string name)
        => model.Aggregates.Values.Single(aggregate => aggregate.Name == name);

    private static void AssertNoWarnings(DatabaseModel model)
        => Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity >= SemanticDiagnosticSeverity.Warning), Messages(model));

    private static void AssertError(DatabaseModel model, string text)
        => Assert.IsTrue(model.Diagnostics.Any(diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains(text, StringComparison.Ordinal)), Messages(model));

    private static void AssertWarning(DatabaseModel model, string text)
        => Assert.IsTrue(model.Diagnostics.Any(diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning && diagnostic.Message.Contains(text, StringComparison.Ordinal)), Messages(model));

    private static string Messages(DatabaseModel model) => string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

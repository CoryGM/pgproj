using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-366: an exclusion constraint's <c>WHERE</c> and element expressions, a publication's row filter, and a statistics object's expressions are compared on PostgreSQL's
/// renderings when both sides have one, so what the server writes its own way is no change and another expression still is. Without renderings, the exclusion
/// <c>WHERE</c> is compared by its canonical tree (it was compared as written), and the others by their canonical forms as before.
/// </summary>
[TestClass]
public sealed class ServerRenderedExclusionPublicationStatisticsDiffTests
{
    private const string Table = "CREATE SCHEMA app; CREATE TABLE app.t (id int, a int, status text, code char(3), flag char(1), d date, name text, amount numeric);";

    [TestMethod]
    [DataRow("(status = 'live')", "status = 'live'::text")]
    [DataRow("(a>0)", "a > 0")]
    [DataRow("(n COLLATE \"C\" <> '')", "(n COLLATE \"C\") <> ''::text")]
    [DataRow("a > 0 AND (status <> 'x' AND id > 1)", "a > 0 AND status <> 'x'::text AND id > 1")]
    public void AnExclusionWhereWrittenAnotherWayIsNoChangeWithoutARendering(string project, string live)
    {
        Assert.IsEmpty(Constraints(new DiffEngine().Diff(Exclusion("id WITH =", live), Exclusion("id WITH =", project))));
        Assert.IsEmpty(Constraints(new DiffEngine().Diff(Exclusion("id WITH =", project), Exclusion("id WITH =", live))));
    }

    [TestMethod]
    [DataRow("(status = 'live')", "status = 'Live'::text")]
    [DataRow("(a > 0)", "a >= 0")]
    [DataRow("(n COLLATE \"C\" <> '')", "n <> ''::text")]
    [DataRow("(a > 0)", null)]
    public void AnotherExclusionWhereIsAChangeBothWaysWithoutARendering(string project, string? live)
    {
        AssertWhereChanged(new DiffEngine().Diff(Exclusion("id WITH =", live), Exclusion("id WITH =", project)));
        AssertWhereChanged(new DiffEngine().Diff(Exclusion("id WITH =", project), Exclusion("id WITH =", live)));
    }

    [TestMethod]
    public void TheExclusionRenderingsDecideWhenBothSidesHaveThem()
    {
        // The canonical forms differ (an IN list against ARRAY with a cast the canonical form keeps); the renderings do not.
        var live = WithExclusionRendering(Exclusion("id WITH =, (lower(code)) WITH =", "a = ANY ((ARRAY[1, 2])::integer[])"), "a = ANY (ARRAY[1, 2])", ["id", "lower((code)::text)"]);
        var project = WithExclusionRendering(Exclusion("id WITH =, (lower(code)) WITH =", "a IN (1, 2)"), "a = ANY (ARRAY[1, 2])", ["id", "lower((code)::text)"]);
        Assert.IsEmpty(Constraints(new DiffEngine().Diff(live, project)));

        var otherWhere = WithExclusionRendering(Exclusion("id WITH =, (lower(code)) WITH =", "a IN (1, 3)"), "a = ANY (ARRAY[1, 3])", ["id", "lower((code)::text)"]);
        var change = Constraints(new DiffEngine().Diff(live, otherWhere)).Single();
        var detail = change.Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.RawExclusionPredicateExpression));
        StringAssert.Contains(detail.NewValue, "1, 3", "the predicate as written is shown");

        var otherKey = WithExclusionRendering(Exclusion("id WITH =, (upper(code)) WITH =", "a IN (1, 2)"), "a = ANY (ARRAY[1, 2])", ["id", "upper((code)::text)"]);
        Assert.IsTrue(Constraints(new DiffEngine().Diff(live, otherKey)).Single().Details.Any(static detail => detail.PropertyName == nameof(ConstraintDefinition.ExclusionElements)));
    }

    [TestMethod]
    public void AnExclusionElementKeepsItsOtherPartsBesideItsRendering()
    {
        // The rendering stands for the expression only: another operator is still a change.
        var live = WithExclusionRendering(Exclusion("(lower(code)) WITH =", null), string.Empty, ["lower((code)::text)"]);
        var project = WithExclusionRendering(Exclusion("(lower(code)) WITH <>", null), string.Empty, ["lower((code)::text)"]);

        Assert.IsTrue(Constraints(new DiffEngine().Diff(live, project)).Single().Details.Any(static detail => detail.PropertyName == nameof(ConstraintDefinition.ExclusionElements)));
    }

    [TestMethod]
    public void WithoutRenderingsAnExclusionElementOnACharColumnStillReadsAsChanged()
    {
        // The documented limit of the fallback: PostgreSQL's ::text on a char column is not folded, so this reads as changed until it can be rendered.
        var live = Exclusion("(lower((code)::text)) WITH =", null);
        var project = Exclusion("(lower(code)) WITH =", null);

        Assert.HasCount(1, Constraints(new DiffEngine().Diff(live, project)));
        Assert.IsEmpty(Constraints(new DiffEngine().Diff(
            WithExclusionRendering(live, string.Empty, ["lower((code)::text)"]),
            WithExclusionRendering(project, string.Empty, ["lower((code)::text)"]))));
    }

    [TestMethod]
    public void ThePublicationFilterRenderingsDecideWhenBothSidesHaveThem()
    {
        var live = WithFilterRendering(Publication("flag = 'Y'::bpchar"), "(flag = 'Y'::bpchar)");
        var project = WithFilterRendering(Publication("flag = 'Y'"), "(flag = 'Y'::bpchar)");
        Assert.IsEmpty(new DiffEngine().Diff(live, project).Modified);

        var other = WithFilterRendering(Publication("flag = 'N'"), "(flag = 'N'::bpchar)");
        Assert.HasCount(1, new DiffEngine().Diff(live, other).Modified);
        Assert.HasCount(1, new DiffEngine().Diff(other, live).Modified);
    }

    [TestMethod]
    public void WithoutAFilterRenderingOnBothSidesTheCanonicalFormIsComparedAsBefore()
    {
        // One side rendered: the canonical forms decide, which keep the cast the server added to a char constant (a change), and see a string constant's ::text as none.
        var live = WithFilterRendering(Publication("flag = 'Y'::bpchar"), "(flag = 'Y'::bpchar)");
        Assert.HasCount(1, new DiffEngine().Diff(live, Publication("flag = 'Y'")).Modified);
        Assert.IsEmpty(new DiffEngine().Diff(Publication("status = 'x'::text"), Publication("status = 'x'")).Modified);
        Assert.HasCount(1, new DiffEngine().Diff(Publication("status = 'x'::text"), Publication("status = 'y'")).Modified);
    }

    [TestMethod]
    public void TheStatisticsRenderingsDecideWhenBothSidesHaveThemAsASet()
    {
        var live = WithStatisticsRendering(Statistics("(amount * '-1.5'::numeric), (lower((code)::text))"), ["lower((code)::text)", "(amount * '-1.5'::numeric)"]);
        var project = WithStatisticsRendering(Statistics("(lower(code)), (amount * -1.5)"), ["(amount * '-1.5'::numeric)", "lower((code)::text)"]);
        Assert.IsEmpty(new DiffEngine().Diff(live, project).Modified);

        var other = WithStatisticsRendering(Statistics("(lower(code)), (amount * 1.5)"), ["(amount * 1.5)", "lower((code)::text)"]);
        var change = new DiffEngine().Diff(live, other).Modified.Single();
        var detail = change.Details.Single(static detail => detail.PropertyName == "Expressions");
        StringAssert.Contains(detail.NewValue, "(amount * 1.5)");
        Assert.HasCount(1, new DiffEngine().Diff(other, live).Modified);
    }

    [TestMethod]
    public void WithoutAStatisticsRenderingOnBothSidesTheCanonicalFormIsComparedAsBefore()
    {
        var live = WithStatisticsRendering(Statistics("(amount * '-1.5'::numeric)"), ["(amount * '-1.5'::numeric)"]);

        Assert.HasCount(1, new DiffEngine().Diff(live, Statistics("(amount * -1.5)")).Modified, "the fallback keeps what it cannot fold");
        Assert.IsEmpty(new DiffEngine().Diff(Statistics("((amount * 2))"), Statistics("(amount * 2)")).Modified);
        Assert.HasCount(1, new DiffEngine().Diff(Statistics("(amount * 2)"), Statistics("(amount * 3)")).Modified);
    }

    private static void AssertWhereChanged(ChangeSet diff)
        => Assert.IsTrue(Constraints(diff).Single().Details.Any(static detail => detail.PropertyName == nameof(ConstraintDefinition.RawExclusionPredicateExpression)));

    private static ModifiedChange[] Constraints(ChangeSet changes) => [.. changes.Modified.Where(static change => change.NodeKind == ChangeNodeKind.Constraint)];

    private static DatabaseModel Exclusion(string elements, string? where)
        => Build(Table.Replace("name text,", "name text, n text,", StringComparison.Ordinal)
            + $" ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree ({elements}){(where is null ? string.Empty : $" WHERE ({where})")};");

    private static DatabaseModel Publication(string filter) => Build(Table + $" CREATE PUBLICATION p FOR TABLE app.t WHERE ({filter});");

    private static DatabaseModel Statistics(string expressions) => Build(Table + $" CREATE STATISTICS app.s ON {expressions} FROM app.t;");

    private static DatabaseModel WithExclusionRendering(DatabaseModel model, string where, IReadOnlyList<string?> keys)
    {
        model.Constraints = model.Constraints.ToDictionary(
            static entry => entry.Key,
            entry => entry.Value.Name == "t_ex" ? entry.Value with { ServerRenderedExclusionPredicate = where, ServerRenderedExclusionKeys = keys } : entry.Value,
            SqlIdentifiers.NameComparer);
        return model;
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

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: what a policy's and a rule's comparison reports when only one thing about it differs, found by mutation testing. A policy that changes only between
/// permissive and restrictive is a change; an expression rendered by the server on one side only is compared on its text, so the same text is no change; and a
/// rule the project states as enabled is the same as one the database has with no state.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PolicyAndRuleDetailDiffTests
{
    private const string Table = "CREATE TABLE public.t (c integer);";

    [TestMethod]
    public void APolicyThatBecomesRestrictiveIsAChange()
    {
        var detail = SingleDetail(
            Build(Table + " CREATE POLICY p ON public.t USING (c > 0);"),
            Build(Table + " CREATE POLICY p ON public.t AS RESTRICTIVE USING (c > 0);"),
            ".p");

        Assert.AreEqual(nameof(PolicyDefinition.IsPermissive), detail.PropertyName);
        Assert.AreEqual("True", detail.OldValue?.ToString());
        Assert.AreEqual("False", detail.NewValue?.ToString());
    }

    [TestMethod]
    [DataRow(true, DisplayName = "the live side rendered")]
    [DataRow(false, DisplayName = "the project rendered")]
    public void AUsingExpressionRenderedOnOneSideOnlyIsComparedOnItsText(bool liveRendered)
    {
        const string sql = Table + " CREATE POLICY p ON public.t USING (c > 0) WITH CHECK (c > 1);";
        var rendered = WithPolicyRendering(Build(sql), "(c > 0)", null);
        var plain = Build(sql);

        Assert.IsTrue(IsEmpty(liveRendered ? Diff(rendered, plain) : Diff(plain, rendered)));
    }

    [TestMethod]
    [DataRow(true, DisplayName = "the live side rendered")]
    [DataRow(false, DisplayName = "the project rendered")]
    public void AWithCheckExpressionRenderedOnOneSideOnlyIsComparedOnItsText(bool liveRendered)
    {
        const string sql = Table + " CREATE POLICY p ON public.t USING (c > 0) WITH CHECK (c > 1);";
        var rendered = WithPolicyRendering(Build(sql), null, "(c > 1)");
        var plain = Build(sql);

        Assert.IsTrue(IsEmpty(liveRendered ? Diff(rendered, plain) : Diff(plain, rendered)));
    }

    [TestMethod]
    public void AChangedWithCheckExpressionWithNoRenderingIsAChange()
    {
        var detail = SingleDetail(
            Build(Table + " CREATE POLICY p ON public.t USING (c > 0) WITH CHECK (c > 1);"),
            Build(Table + " CREATE POLICY p ON public.t USING (c > 0) WITH CHECK (c > 2);"),
            ".p");

        Assert.AreEqual("WithCheckExpression", detail.PropertyName);
    }

    [TestMethod]
    public void ARuleTheProjectStatesAsEnabledIsTheSameAsOneWithNoState()
    {
        const string rule = Table + " CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTHING;";

        Assert.IsTrue(IsEmpty(Diff(Build(rule), Build(rule + " ALTER TABLE public.t ENABLE RULE r;"))));
    }

    [TestMethod]
    public void ARuleTheProjectDisablesIsAChangeFromEnabled()
    {
        const string rule = Table + " CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTHING;";

        var detail = SingleDetail(Build(rule), Build(rule + " ALTER TABLE public.t DISABLE RULE r;"), ".r");

        Assert.AreEqual(nameof(RuleDefinition.EnabledState), detail.PropertyName);
        Assert.AreEqual("ENABLE", detail.OldValue?.ToString());
        Assert.AreEqual("DISABLE", detail.NewValue?.ToString());
    }

    [TestMethod]
    [DataRow(true, DisplayName = "the live side rendered")]
    [DataRow(false, DisplayName = "the project rendered")]
    public void ARuleRenderedOnOneSideOnlyIsComparedOnItsText(bool liveRendered)
    {
        const string rule = Table + " CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTHING;";
        var rendered = Build(rule);
        rendered.Rules = rendered.Rules.ToDictionary(static pair => pair.Key, static pair => pair.Value with { ServerRenderedDefinition = "CREATE RULE r AS ON INSERT TO public.t DO NOTHING" }, SqlIdentifiers.NameComparer);
        var plain = Build(rule);

        Assert.IsTrue(IsEmpty(liveRendered ? Diff(rendered, plain) : Diff(plain, rendered)));
    }

    private static DatabaseModel WithPolicyRendering(DatabaseModel model, string? usingRendering, string? withCheckRendering)
    {
        model.Policies = model.Policies.ToDictionary(
            static pair => pair.Key,
            pair => pair.Value with { ServerRenderedUsing = usingRendering, ServerRenderedWithCheck = withCheckRendering },
            SqlIdentifiers.NameComparer);
        return model;
    }

    private static ModificationDetail SingleDetail(DatabaseModel live, DatabaseModel project, string nodeSuffix)
    {
        var changes = Diff(live, project);
        Assert.IsEmpty(changes.Added);
        Assert.IsEmpty(changes.Removed);
        return changes.Modified.Single(change => change.NodeId.EndsWith(nodeSuffix, StringComparison.Ordinal)).Details.Single();
    }

    private static ChangeSet Diff(DatabaseModel live, DatabaseModel project) => new DiffEngine().Diff(live, project);

    private static bool IsEmpty(ChangeSet changes) => changes.Added.Count == 0 && changes.Removed.Count == 0 && changes.Modified.Count == 0;

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

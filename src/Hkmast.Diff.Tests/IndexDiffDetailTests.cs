using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: each detail an index's modification records, checked on its own, with the values it shows: its access method and uniqueness, a cluster or replica
/// identity only as it becomes so, its keys (their number, an expression key without a canonical form, an operator class in use under another schema, and how a
/// key is shown), and its predicate's fallbacks. Found by mutation testing of <see cref="DiffEngine"/>'s index details.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class IndexDiffDetailTests
{
    private const string Table = "CREATE TABLE public.t (a integer, b integer, c text);";

    [TestMethod]
    public void AnIndexWithAnotherAccessMethodRecordsIt()
    {
        var detail = Detail("CREATE INDEX i ON public.t (a);", "CREATE INDEX i ON public.t USING hash (a);", nameof(IndexDefinition.AccessMethod));

        Assert.AreEqual("btree", detail.OldValue);
        Assert.AreEqual("hash", detail.NewValue);
    }

    [TestMethod]
    public void AnIndexThatBecomesUniqueRecordsIt()
    {
        var detail = Detail("CREATE INDEX i ON public.t (a);", "CREATE UNIQUE INDEX i ON public.t (a);", nameof(IndexDefinition.IsUnique));

        Assert.AreEqual(bool.FalseString, detail.OldValue);
        Assert.AreEqual(bool.TrueString, detail.NewValue);
    }

    [TestMethod]
    public void AnIndexThatStopsBeingTheClusterOrTheReplicaIdentityIsNoChange()
    {
        // Only what the project states, and only that it becomes so (G-255, G-256).
        var oldModel = Build(Table + "CREATE UNIQUE INDEX i ON public.t (a); ALTER TABLE public.t ALTER COLUMN a SET NOT NULL; ALTER TABLE public.t CLUSTER ON i; ALTER TABLE public.t REPLICA IDENTITY USING INDEX i;");
        var newModel = Build(Table + "CREATE UNIQUE INDEX i ON public.t (a); ALTER TABLE public.t ALTER COLUMN a SET NOT NULL;");

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedIndexes);
    }

    [TestMethod]
    public void AnIndexWithAnotherNumberOfKeysRecordsItsKeys()
    {
        var detail = Detail("CREATE INDEX i ON public.t (a);", "CREATE INDEX i ON public.t (a, b);", nameof(IndexDefinition.KeyElements));

        Assert.AreEqual("a ASC", detail.OldValue);
        Assert.AreEqual("a ASC, b ASC", detail.NewValue);
    }

    [TestMethod]
    public void AnExpressionKeyWithoutACanonicalFormIsComparedAsWritten()
    {
        var oldModel = WithKeys(Build(Table + "CREATE INDEX i ON public.t (a);"), new IndexKeyElementDefinition(null, "lower(c)", null, null, [], false, null));
        var newModel = WithKeys(Build(Table + "CREATE INDEX i ON public.t (a);"), new IndexKeyElementDefinition(null, "upper(c)", null, null, [], false, null));

        var detail = IndexChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(IndexDefinition.KeyElements));

        Assert.AreEqual("lower(c) ASC", detail.OldValue);
        Assert.AreEqual("upper(c) ASC", detail.NewValue);
    }

    [TestMethod]
    public void AClassWrittenWithoutASchemaIsNotAClassInUseWhoseNameOnlyEndsTheSame()
    {
        // text_ops is the class in use only when the live key uses s.text_ops, not s.my_text_ops (G-354).
        var oldModel = WithKeys(Build(Table + "CREATE INDEX i ON public.t (a);"), new IndexKeyElementDefinition("c", null, null, null, [], false, null) { ServerOperatorClassName = "s.my_text_ops" });
        var newModel = WithKeys(Build(Table + "CREATE INDEX i ON public.t (a);"), new IndexKeyElementDefinition("c", null, null, "text_ops", [], false, null));

        Assert.HasCount(1, new DiffEngine().Execute(oldModel, newModel).ModifiedIndexes);
    }

    [TestMethod]
    public void AClassWrittenWithoutASchemaIsTheClassInUseInAnotherSchema()
    {
        var oldModel = WithKeys(Build(Table + "CREATE INDEX i ON public.t (a);"), new IndexKeyElementDefinition("c", null, null, null, [], false, null) { ServerOperatorClassName = "s.text_ops" });
        var newModel = WithKeys(Build(Table + "CREATE INDEX i ON public.t (a);"), new IndexKeyElementDefinition("c", null, null, "text_ops", [], false, null));

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedIndexes);
    }

    [TestMethod]
    public void AKeyIsShownWithEverythingItStates()
    {
        var oldModel = Build(Table + "CREATE INDEX i ON public.t (a);");
        var newModel = WithKeys(
            Build(Table + "CREATE INDEX i ON public.t (a);"),
            new IndexKeyElementDefinition("c", null, "\"C\"", "text_ops", [], true, false),
            new IndexKeyElementDefinition(null, "lower(c)", null, null, [], false, true),
            new IndexKeyElementDefinition(null, null, null, null, [], false, null));

        var detail = IndexChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(IndexDefinition.KeyElements));

        Assert.AreEqual("a ASC", detail.OldValue);
        Assert.AreEqual("c COLLATE \"C\" text_ops DESC NULLS LAST, lower(c) ASC NULLS FIRST, <expr> ASC", detail.NewValue);
    }

    [TestMethod]
    public void AChangedPredicateIsShownAsWritten()
    {
        var oldModel = Build(Table + "CREATE INDEX i ON public.t (a) WHERE b>0;");
        var newModel = Build(Table + "CREATE INDEX i ON public.t (a) WHERE b>1;");

        var detail = IndexChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(IndexDefinition.PredicateExpressionNode));

        var oldIndex = oldModel.Indexes.Values.Single();
        var newIndex = newModel.Indexes.Values.Single();
        Assert.AreNotEqual(oldIndex.NormalizedPredicateExpression, oldIndex.RawPredicateExpression);
        Assert.AreEqual(oldIndex.RawPredicateExpression, detail.OldValue);
        Assert.AreEqual(newIndex.RawPredicateExpression, detail.NewValue);
    }

    [TestMethod]
    public void APredicateWithACanonicalFormOnOneSideOnlyIsComparedByItsTree()
    {
        var oldModel = WithIndex(Build(Table + "CREATE INDEX i ON public.t (a) WHERE b > 0;"), static index => index with { PredicateExpressionNode = Tree("b"), NormalizedExpressions = ["b > 0"] });
        var newModel = WithIndex(Build(Table + "CREATE INDEX i ON public.t (a) WHERE b > 0;"), static index => index with { PredicateExpressionNode = Tree("b"), NormalizedExpressions = ["b > 0"], NormalizedPredicateExpression = null });

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedIndexes);
    }

    [TestMethod]
    public void APredicateWithoutCanonicalFormsWhoseTreesDifferIsAChange()
    {
        var oldModel = WithIndex(Build(Table + "CREATE INDEX i ON public.t (a) WHERE b > 0;"), static index => index with { PredicateExpressionNode = Tree("a"), NormalizedExpressions = ["same"], NormalizedPredicateExpression = null });
        var newModel = WithIndex(Build(Table + "CREATE INDEX i ON public.t (a) WHERE b > 0;"), static index => index with { PredicateExpressionNode = Tree("b"), NormalizedExpressions = ["same"], NormalizedPredicateExpression = null });

        var change = IndexChange(oldModel, newModel);

        Assert.IsTrue(change.Details.Any(static detail => detail.PropertyName == nameof(IndexDefinition.PredicateExpressionNode)));
    }

    /// <summary>A predicate's tree, <c>column &gt; 0</c>, built afresh each time so two of them are compared node by node.</summary>
    private static ExpressionNode Tree(string column) => ExpressionNode.Operator(">", [ExpressionNode.Identifier(column), ExpressionNode.Literal("0")]);

    private static ModificationDetail Detail(string oldIndex, string newIndex, string propertyName)
        => IndexChange(Build(Table + oldIndex), Build(Table + newIndex)).Details.Single(detail => detail.PropertyName == propertyName);

    private static SemanticObjectModification<IndexDefinition> IndexChange(DatabaseModel oldModel, DatabaseModel newModel)
        => new DiffEngine().Execute(oldModel, newModel).ModifiedIndexes.Single();

    private static DatabaseModel WithKeys(DatabaseModel model, params IndexKeyElementDefinition[] keys)
        => WithIndex(model, index => index with { KeyElements = keys });

    private static DatabaseModel WithIndex(DatabaseModel model, Func<IndexDefinition, IndexDefinition> change)
    {
        model.Indexes = model.Indexes.ToDictionary(static entry => entry.Key, entry => change(entry.Value), StringComparer.OrdinalIgnoreCase);
        return model;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

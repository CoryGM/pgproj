using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: each detail a constraint's modification records, checked on its own, with the values it shows, and the conditions that decide which comparison applies
/// (a temporal key's ordered columns, a key's clustering and replica identity only as they become so, the check and exclusion predicates' fallbacks, and the
/// lists PostgreSQL's rendering of a check settles). Found by mutation testing of <see cref="DiffEngine"/>'s constraint details.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ConstraintDiffDetailTests
{
    private const string Tables = "CREATE TABLE public.p (id integer PRIMARY KEY, id2 integer, UNIQUE (id, id2), UNIQUE (id2)); CREATE SCHEMA other; CREATE TABLE other.p (id integer PRIMARY KEY);";

    [TestMethod]
    public void AConstraintThatChangesKindRecordsItsType()
    {
        var detail = Detail("CONSTRAINT c UNIQUE (a)", "CONSTRAINT c PRIMARY KEY (a)", nameof(ConstraintDefinition.ConstraintType));

        StringAssert.Contains(detail.OldValue, "UNIQUE", StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(detail.NewValue, "PRIMARY", StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void AChangedPrimaryKeyRecordsItsColumns()
    {
        var detail = Detail("CONSTRAINT c PRIMARY KEY (a)", "CONSTRAINT c PRIMARY KEY (b)", nameof(ConstraintDefinition.PrimaryKeyColumns));

        Assert.AreEqual("a", detail.OldValue);
        Assert.AreEqual("b", detail.NewValue);
    }

    [TestMethod]
    public void AChangedUniqueKeyRecordsItsColumns()
    {
        var detail = Detail("CONSTRAINT c UNIQUE (a)", "CONSTRAINT c UNIQUE (b)", nameof(ConstraintDefinition.UniqueColumns));

        Assert.AreEqual("a", detail.OldValue);
        Assert.AreEqual("b", detail.NewValue);
    }

    [TestMethod]
    public void AKeyThatBecomesTemporalComparesItsColumnsInOrder()
    {
        // The same columns in another order are another temporal key (G-121), when either side is one.
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c UNIQUE (a, b));");
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c UNIQUE (b, a));"), static constraint => constraint with { WithoutOverlaps = true });

        var change = ConstraintChange(oldModel, newModel);

        var detail = change.Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.UniqueColumns));
        Assert.AreEqual("a, b", detail.OldValue);
        Assert.AreEqual("b, a", detail.NewValue);
    }

    [TestMethod]
    [DataRow("REFERENCES public.p (id)", "REFERENCES other.p (id)", nameof(ConstraintDefinition.ForeignKeyReferencedSchemaName))]
    [DataRow("REFERENCES public.p (id)", "REFERENCES public.p (id2)", nameof(ConstraintDefinition.ForeignKeyReferencedColumns))]
    [DataRow("REFERENCES public.p (id) ON UPDATE CASCADE", "REFERENCES public.p (id) ON UPDATE RESTRICT", nameof(ConstraintDefinition.ForeignKeyUpdateAction))]
    [DataRow("REFERENCES public.p (id) ON DELETE CASCADE", "REFERENCES public.p (id) ON DELETE RESTRICT", nameof(ConstraintDefinition.ForeignKeyDeleteAction))]
    [DataRow("REFERENCES public.p (id) MATCH SIMPLE", "REFERENCES public.p (id) MATCH FULL", nameof(ConstraintDefinition.ForeignKeyMatchType))]
    [DataRow("REFERENCES public.p (id)", "REFERENCES public.p (id) DEFERRABLE", nameof(ConstraintDefinition.IsDeferrable))]
    [DataRow("REFERENCES public.p (id) DEFERRABLE", "REFERENCES public.p (id) DEFERRABLE INITIALLY DEFERRED", nameof(ConstraintDefinition.IsInitiallyDeferred))]
    public void AChangedForeignKeyRecordsWhatChanged(string oldReference, string newReference, string propertyName)
    {
        var oldModel = Build($"{Tables} CREATE TABLE public.t (a integer, b integer, CONSTRAINT c FOREIGN KEY (a) {oldReference});");
        var newModel = Build($"{Tables} CREATE TABLE public.t (a integer, b integer, CONSTRAINT c FOREIGN KEY (a) {newReference});");

        var change = ConstraintChange(oldModel, newModel);

        Assert.IsTrue(change.Details.Any(detail => detail.PropertyName == propertyName), string.Join(", ", change.Details.Select(static detail => detail.PropertyName)));
    }

    [TestMethod]
    public void AForeignKeyToAnotherTableRecordsTheTable()
    {
        var oldModel = Build("CREATE TABLE public.p (id integer PRIMARY KEY); CREATE TABLE public.q (id integer PRIMARY KEY); CREATE TABLE public.t (a integer, CONSTRAINT c FOREIGN KEY (a) REFERENCES public.p (id));");
        var newModel = Build("CREATE TABLE public.p (id integer PRIMARY KEY); CREATE TABLE public.q (id integer PRIMARY KEY); CREATE TABLE public.t (a integer, CONSTRAINT c FOREIGN KEY (a) REFERENCES public.q (id));");

        var detail = ConstraintChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.ForeignKeyReferencedTable));

        Assert.AreEqual("p", detail.OldValue);
        Assert.AreEqual("q", detail.NewValue);
    }

    [TestMethod]
    public void AForeignKeyOnOtherColumnsRecordsThem()
    {
        var detail = Detail("CONSTRAINT c FOREIGN KEY (a) REFERENCES public.t (a)", "CONSTRAINT c FOREIGN KEY (b) REFERENCES public.t (a)", nameof(ConstraintDefinition.ForeignKeyColumns), "UNIQUE (a),");

        Assert.AreEqual("a", detail.OldValue);
        Assert.AreEqual("b", detail.NewValue);
    }

    [TestMethod]
    public void AKeyThatBecomesTheClusterOrTheReplicaIdentityRecordsIt()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c PRIMARY KEY (a));");
        var newModel = Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c PRIMARY KEY (a)); ALTER TABLE public.t CLUSTER ON c; ALTER TABLE public.t REPLICA IDENTITY USING INDEX c;");

        var change = ConstraintChange(oldModel, newModel);

        var clustered = change.Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.IsClustered));
        Assert.AreEqual(bool.FalseString, clustered.OldValue);
        Assert.AreEqual(bool.TrueString, clustered.NewValue);
        var identity = change.Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.IsReplicaIdentity));
        Assert.AreEqual(bool.FalseString, identity.OldValue);
        Assert.AreEqual(bool.TrueString, identity.NewValue);
    }

    [TestMethod]
    public void AKeyThatStopsBeingTheClusterOrTheReplicaIdentityIsNoChange()
    {
        // Only what the project states, and only that it becomes so (G-255, G-256).
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c PRIMARY KEY (a)); ALTER TABLE public.t CLUSTER ON c; ALTER TABLE public.t REPLICA IDENTITY USING INDEX c;");
        var newModel = Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c PRIMARY KEY (a));");

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedConstraints);
    }

    [TestMethod]
    public void AValidatedConstraintSatisfiesOneStatedNotValid()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));");
        var newModel = Build("CREATE TABLE public.t (a integer, b integer); ALTER TABLE public.t ADD CONSTRAINT c CHECK (a > 0) NOT VALID;");

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedConstraints);
    }

    [TestMethod]
    public void AnExclusionConstraintWithAnotherAccessMethodRecordsIt()
    {
        var detail = Detail("CONSTRAINT c EXCLUDE USING gist (a WITH =)", "CONSTRAINT c EXCLUDE USING btree (a WITH =)", nameof(ConstraintDefinition.ExclusionAccessMethod));

        Assert.AreEqual("gist", detail.OldValue);
        Assert.AreEqual("btree", detail.NewValue);
    }

    [TestMethod]
    public void AnExclusionPredicateRenderedOnOneSideOnlyIsComparedOnItsCanonicalForm()
    {
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c EXCLUDE USING btree (a WITH =) WHERE (b > 0));"), static constraint => constraint with { ServerRenderedExclusionPredicate = "(b > 0)" });
        var newModel = Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c EXCLUDE USING btree (a WITH =) WHERE (b > 0));");

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedConstraints);
    }

    [TestMethod]
    public void AnExclusionPredicateWithACanonicalFormOnOneSideOnlyIsComparedAsWritten()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c EXCLUDE USING btree (a WITH =) WHERE (b > 0));");
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c EXCLUDE USING btree (a WITH =) WHERE (b > 0));"), static constraint => constraint with { NormalizedExclusionPredicateExpression = null });

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedConstraints);
    }

    [TestMethod]
    public void AnExclusionConstraintWithAnotherElementCountRecordsItsElements()
    {
        var detail = Detail("CONSTRAINT c EXCLUDE USING btree (a WITH =)", "CONSTRAINT c EXCLUDE USING btree (a WITH =, b WITH =)", nameof(ConstraintDefinition.ExclusionElements));

        Assert.AreEqual("a WITH =", detail.OldValue);
        Assert.AreEqual("a WITH =, b WITH =", detail.NewValue);
    }

    [TestMethod]
    public void AnExclusionElementIsShownWithEverythingItStates()
    {
        var oldModel = Build("CREATE TABLE public.t (a text, b integer, CONSTRAINT c EXCLUDE USING btree (a WITH =));");
        var newModel = WithConstraint(
            Build("CREATE TABLE public.t (a text, b integer, CONSTRAINT c EXCLUDE USING btree (a WITH =));"),
            static constraint => constraint with
            {
                ExclusionElements =
                [
                    new ConstraintExclusionElementDefinition("a", null, "=") { CollationName = "\"C\"", OperatorClassName = "text_ops", OperatorClassOptions = ["siglen=8", "x=1"], IsDescending = true, NullsFirst = false },
                    new ConstraintExclusionElementDefinition(null, "lower(a)", "=") { NullsFirst = true },
                    new ConstraintExclusionElementDefinition(null, null, "="),
                ],
            });

        var detail = ConstraintChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.ExclusionElements));

        Assert.AreEqual("a WITH =", detail.OldValue);
        Assert.AreEqual("a COLLATE \"C\" text_ops (siglen=8, x=1) DESC NULLS LAST WITH =, lower(a) NULLS FIRST WITH =, <expr> WITH =", detail.NewValue);
    }

    [TestMethod]
    public void ACheckWithACanonicalFormOnOneSideOnlyIsComparedByItsTree()
    {
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("a"), NormalizedExpressions = ["a > 0"] });
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("a"), NormalizedExpressions = ["a > 0"], NormalizedCheckExpression = null });

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedConstraints);
    }

    [TestMethod]
    public void ACheckWithoutCanonicalFormsIsComparedByItsNormalizedExpressions()
    {
        // Neither side has a canonical form, so the trees and the normalized expressions decide, and the change shows those expressions.
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("a"), NormalizedCheckExpression = null, NormalizedExpressions = ["old form"] });
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("a"), NormalizedCheckExpression = null, NormalizedExpressions = ["new form"] });

        var detail = ConstraintChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.CheckExpressionNode));

        Assert.AreEqual("old form", detail.OldValue);
        Assert.AreEqual("new form", detail.NewValue);
    }

    [TestMethod]
    public void ACheckWithoutCanonicalFormsOrNormalizedExpressionsShowsTheChecksAsWritten()
    {
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("a"), NormalizedCheckExpression = null, NormalizedExpressions = [] });
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 1));"), static constraint => constraint with { CheckExpressionNode = Tree("b"), NormalizedCheckExpression = null, NormalizedExpressions = [] });

        var detail = ConstraintChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.CheckExpressionNode));

        Assert.AreEqual(oldModel.Constraints.Values.Single(static constraint => constraint.Name == "c").RawCheckExpression, detail.OldValue);
        Assert.AreEqual(newModel.Constraints.Values.Single(static constraint => constraint.Name == "c").RawCheckExpression, detail.NewValue);
        StringAssert.Contains(detail.NewValue, "1");
    }

    [TestMethod]
    public void ACheckWithNothingToShowShowsNothing()
    {
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("a"), NormalizedCheckExpression = null, NormalizedExpressions = [], RawCheckExpression = null });
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("b"), NormalizedCheckExpression = null, NormalizedExpressions = [], RawCheckExpression = null });

        var detail = ConstraintChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.CheckExpressionNode));

        Assert.AreEqual(string.Empty, detail.OldValue);
        Assert.AreEqual(string.Empty, detail.NewValue);
    }

    [TestMethod]
    public void AnExclusionKeyUnderATopLevelCollateOnOneSideIsNotComparedByItsRendering()
    {
        // G-366: a key written (expression COLLATE x) is compared as PostgreSQL stores it, so the renderings, which differ here, do not stand for it.
        var oldModel = WithConstraint(
            Build("CREATE TABLE public.t (a integer, b integer, n text, CONSTRAINT c EXCLUDE USING btree (lower(n) WITH =));"),
            static constraint => constraint with
            {
                ExclusionElements = [new ConstraintExclusionElementDefinition(null, "lower(n)", "=") { NormalizedExpression = "lower(n)", HasTopLevelCollate = true }],
                ServerRenderedExclusionKeys = ["lower(n)"],
            });
        var newModel = WithConstraint(
            Build("CREATE TABLE public.t (a integer, b integer, n text, CONSTRAINT c EXCLUDE USING btree (lower(n) WITH =));"),
            static constraint => constraint with
            {
                ExclusionElements = [new ConstraintExclusionElementDefinition(null, "lower(n)", "=") { NormalizedExpression = "lower(n)" }],
                ServerRenderedExclusionKeys = ["upper(n)"],
            });

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedConstraints);
    }

    [TestMethod]
    public void ACheckWithoutCanonicalFormsWhoseTreesDifferIsAChangeEvenWithTheSameNormalizedExpressions()
    {
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("a"), NormalizedCheckExpression = null, NormalizedExpressions = ["same"] });
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { CheckExpressionNode = Tree("b"), NormalizedCheckExpression = null, NormalizedExpressions = ["same"] });

        var change = ConstraintChange(oldModel, newModel);

        Assert.IsTrue(change.Details.Any(static detail => detail.PropertyName == nameof(ConstraintDefinition.CheckExpressionNode)));
    }

    [TestMethod]
    public void TheSameRenderingOfACheckSettlesItsLists()
    {
        // G-443: the lists are read from the expression, so the same rendering means the same lists, however each side read them.
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { ServerRenderedCheck = "(a > 0)", ReferencedColumns = ["a"] });
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { ServerRenderedCheck = "(a > 0)", ReferencedColumns = ["b"] });

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedConstraints);
    }

    [TestMethod]
    public void ADifferentRenderingOfACheckStillComparesItsLists()
    {
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { ServerRenderedCheck = "(a > 0)", ReferencedColumns = ["a"] });
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), static constraint => constraint with { ServerRenderedCheck = "(a > 1)", ReferencedColumns = ["b"] });

        var change = ConstraintChange(oldModel, newModel);

        Assert.IsTrue(change.Details.Any(static detail => detail.PropertyName == nameof(ConstraintDefinition.ReferencedColumns)));
    }

    [TestMethod]
    [DataRow(nameof(ConstraintDefinition.ReferencedTables))]
    [DataRow(nameof(ConstraintDefinition.ReferencedColumns))]
    [DataRow(nameof(ConstraintDefinition.ReferencedTypes))]
    [DataRow(nameof(ConstraintDefinition.ReferencedFunctions))]
    public void AChangedReferenceListIsRecorded(string propertyName)
    {
        var oldModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), constraint => WithList(constraint, propertyName, "s.one"));
        var newModel = WithConstraint(Build("CREATE TABLE public.t (a integer, b integer, CONSTRAINT c CHECK (a > 0));"), constraint => WithList(constraint, propertyName, "s.two"));

        var detail = ConstraintChange(oldModel, newModel).Details.Single(detail => detail.PropertyName == propertyName);

        Assert.AreEqual("s.one", detail.OldValue);
        Assert.AreEqual("s.two", detail.NewValue);
    }

    /// <summary>A check's tree, <c>column &gt; 0</c>, built afresh each time so two of them are compared node by node.</summary>
    private static ExpressionNode Tree(string column) => ExpressionNode.Operator(">", [ExpressionNode.Identifier(column), ExpressionNode.Literal("0")]);

    private static ConstraintDefinition WithList(ConstraintDefinition constraint, string propertyName, string value)
        => propertyName switch
        {
            nameof(ConstraintDefinition.ReferencedTables) => constraint with { ReferencedTables = [value] },
            nameof(ConstraintDefinition.ReferencedColumns) => constraint with { ReferencedColumns = [value] },
            nameof(ConstraintDefinition.ReferencedTypes) => constraint with { ReferencedTypes = [value] },
            _ => constraint with { ReferencedFunctions = [value] },
        };

    private static ModificationDetail Detail(string oldConstraint, string newConstraint, string propertyName, string prefix = "")
        => ConstraintChange(Build($"CREATE TABLE public.t (a integer, b integer, {prefix} {oldConstraint});"), Build($"CREATE TABLE public.t (a integer, b integer, {prefix} {newConstraint});"))
            .Details.Single(detail => detail.PropertyName == propertyName);

    private static SemanticObjectModification<ConstraintDefinition> ConstraintChange(DatabaseModel oldModel, DatabaseModel newModel)
        => new DiffEngine().Execute(oldModel, newModel).ModifiedConstraints.Single(static change => change.NewNode.Name == "c");

    /// <summary>The model with its constraint <c>c</c> changed by <paramref name="change"/>.</summary>
    private static DatabaseModel WithConstraint(DatabaseModel model, Func<ConstraintDefinition, ConstraintDefinition> change)
    {
        model.Constraints = model.Constraints.ToDictionary(
            static entry => entry.Key,
            entry => entry.Value.Name == "c" ? change(entry.Value) : entry.Value,
            StringComparer.OrdinalIgnoreCase);
        return model;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: each detail a table's modification records, checked on its own, with the values it shows, so that leaving one out (a change no longer detected) or
/// showing it wrong fails a test. Found by mutation testing of <see cref="DiffEngine"/>'s table details.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TableDiffDetailTests
{
    [TestMethod]
    public void AConstraintAddedIsRecordedInTheTablesConstraintKeysAndNames()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer);");
        var newModel = Build("CREATE TABLE public.t (a integer, CONSTRAINT a_positive CHECK (a > 0));");

        var table = TableChange(new DiffEngine().Execute(oldModel, newModel));

        var keys = table.Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.ConstraintKeys));
        Assert.AreEqual(string.Empty, keys.OldValue);
        StringAssert.Contains(keys.NewValue, "a_positive");
        var names = table.Details.Single(static detail => detail.PropertyName == "Constraints");
        Assert.AreEqual("a_positive", names.NewValue);
    }

    [TestMethod]
    public void AnIndexAddedIsRecordedInTheTablesIndexes()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer);");
        var newModel = Build("CREATE TABLE public.t (a integer); CREATE INDEX t_a ON public.t (a);");

        var table = TableChange(new DiffEngine().Execute(oldModel, newModel));

        Assert.AreEqual("t_a", table.Details.Single(static detail => detail.PropertyName == "Indexes").NewValue);
    }

    [TestMethod]
    public void AModifiedIndexIsNamedOnItsTable()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer); CREATE INDEX t_i ON public.t (a);");
        var newModel = Build("CREATE TABLE public.t (a integer, b integer); CREATE INDEX t_i ON public.t (b);");

        var table = TableChange(new DiffEngine().Execute(oldModel, newModel));

        Assert.AreEqual("t_i", table.Details.Single(static detail => detail.PropertyName == "ModifiedIndexes").NewValue);
    }

    [TestMethod]
    public void AModifiedConstraintIsNamedOnItsTableEvenWhenItsCommentChangesToo()
    {
        // Only a constraint whose sole change is its comment is left out (G-161); one that changes and is commented anew is still a change to the table.
        var oldModel = Build("CREATE TABLE public.t (a integer, CONSTRAINT c CHECK (a > 0)); COMMENT ON CONSTRAINT c ON public.t IS 'old';");
        var newModel = Build("CREATE TABLE public.t (a integer, CONSTRAINT c CHECK (a > 1)); COMMENT ON CONSTRAINT c ON public.t IS 'new';");

        var table = TableChange(new DiffEngine().Execute(oldModel, newModel));

        Assert.AreEqual("c", table.Details.Single(static detail => detail.PropertyName == "ModifiedConstraints").NewValue);
    }

    [TestMethod]
    public void AConstraintWhoseOnlyChangeIsItsCommentIsNotAChangeToTheTable()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, CONSTRAINT c CHECK (a > 0)); COMMENT ON CONSTRAINT c ON public.t IS 'old';");
        var newModel = Build("CREATE TABLE public.t (a integer, CONSTRAINT c CHECK (a > 0)); COMMENT ON CONSTRAINT c ON public.t IS 'new';");

        var result = new DiffEngine().Execute(oldModel, newModel);

        Assert.IsEmpty(result.ModifiedTables);
        Assert.HasCount(1, result.ModifiedConstraints);
    }

    [TestMethod]
    public void ATablePairedUnderItsKeyWithAnotherNameOrSchemaRecordsBoth()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer);");
        var newModel = Build("CREATE TABLE public.t (a integer);");
        newModel.Tables = newModel.Tables.ToDictionary(
            static entry => entry.Key,
            static entry => entry.Value with { Name = "t2", SchemaName = "other" },
            StringComparer.OrdinalIgnoreCase);

        var table = TableChange(new DiffEngine().Execute(oldModel, newModel));

        var name = table.Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.Name));
        Assert.AreEqual("t", name.OldValue);
        Assert.AreEqual("t2", name.NewValue);
        var schema = table.Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.SchemaName));
        Assert.AreEqual("public", schema.OldValue);
        Assert.AreEqual("other", schema.NewValue);
    }

    [TestMethod]
    public void AMissingConstraintIsReportedByTheTableComparisonOnBothSides()
    {
        // A table naming a constraint the model does not have is malformed; each side's lookup says so, under its own name.
        var oldModel = WithMissingConstraint(Build("CREATE TABLE public.t (a integer);"), withoutCluster: false);
        var newModel = WithMissingConstraint(Build("CREATE TABLE public.t (a integer);"), withoutCluster: true);

        var result = new DiffEngine().Execute(oldModel, newModel);

        var sources = result.Diagnostics.Select(static diagnostic => diagnostic.Source).ToArray();
        CollectionAssert.Contains(sources, "BuildTableModificationDetails(old)");
        CollectionAssert.Contains(sources, "BuildTableModificationDetails(new)");
        // The SET WITHOUT CLUSTER check reads the live side's constraints again, and says so the same way.
        Assert.AreEqual(2, sources.Count(static source => source == "BuildTableModificationDetails(old)"));
    }

    [TestMethod]
    public void ForeignTableOptionsAreShownInFull()
    {
        const string server = "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w;";
        var oldModel = Build(server + "CREATE FOREIGN TABLE public.f (a integer) SERVER s OPTIONS (schema_name 'x', table_name 'f');");
        var newModel = Build(server + "CREATE FOREIGN TABLE public.f (a integer) SERVER s OPTIONS (schema_name 'x', table_name 'g');");

        var table = TableChange(new DiffEngine().Execute(oldModel, newModel));

        var options = table.Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.ForeignOptions));
        Assert.AreEqual("schema_name=x, table_name=f", options.OldValue);
        Assert.AreEqual("schema_name=x, table_name=g", options.NewValue);
    }

    [TestMethod]
    public void AForeignTableOptionNamedByAVariableIsNoChange()
    {
        // The value of an option a variable names is never compared (G-336), though it is shown differently.
        const string server = "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w;";
        var oldModel = Build(server + "CREATE FOREIGN TABLE public.f (a integer) SERVER s OPTIONS (table_name 'f');");
        var newModel = Build(server + "CREATE FOREIGN TABLE public.f (a integer) SERVER s OPTIONS (table_name 'f');");
        newModel.Tables = newModel.Tables.ToDictionary(
            static entry => entry.Key,
            static entry => entry.Value with { ForeignOptions = [new ForeignOptionDefinition("table_name", null, "remote_table")] },
            StringComparer.OrdinalIgnoreCase);

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedTables);
    }

    [TestMethod]
    public void AReplicaIdentityStatedOverTheDefaultShowsTheDefault()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer);");
        var newModel = Build("CREATE TABLE public.t (a integer); ALTER TABLE public.t REPLICA IDENTITY FULL;");

        var detail = TableChange(new DiffEngine().Execute(oldModel, newModel)).Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.ReplicaIdentity));

        Assert.AreEqual("DEFAULT", detail.OldValue);
        Assert.AreEqual("FULL", detail.NewValue);
    }

    [TestMethod]
    public void SetWithoutClusterOnAClusteredTableShowsTheChange()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer); CREATE INDEX t_a ON public.t (a); ALTER TABLE public.t CLUSTER ON t_a;");
        var newModel = Build("CREATE TABLE public.t (a integer); CREATE INDEX t_a ON public.t (a); ALTER TABLE public.t SET WITHOUT CLUSTER;");

        var detail = TableChange(new DiffEngine().Execute(oldModel, newModel)).Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.WithoutCluster));

        Assert.AreEqual(bool.FalseString, detail.OldValue);
        Assert.AreEqual(bool.TrueString, detail.NewValue);
    }

    [TestMethod]
    public void InternalTriggersDisabledOverEnabledShowTheEnabledState()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer);");
        var newModel = Build("CREATE TABLE public.t (a integer); ALTER TABLE public.t DISABLE TRIGGER ALL;");

        var detail = TableChange(new DiffEngine().Execute(oldModel, newModel)).Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.InternalTriggerState));

        Assert.AreEqual("ENABLE", detail.OldValue);
        Assert.AreEqual("DISABLE", detail.NewValue);
    }

    [TestMethod]
    public void APartitionMovedToAParentInAnotherSchemaRecordsTheParentsSchema()
    {
        const string parents = "CREATE SCHEMA a; CREATE SCHEMA b;"
            + " CREATE TABLE a.parent (k integer) PARTITION BY LIST (k); CREATE TABLE b.parent (k integer) PARTITION BY LIST (k);";
        var oldModel = Build(parents + " CREATE TABLE public.p PARTITION OF a.parent FOR VALUES IN (1);");
        var newModel = Build(parents + " CREATE TABLE public.p PARTITION OF b.parent FOR VALUES IN (1);");

        var table = new DiffEngine().Execute(oldModel, newModel).ModifiedTables.Single(static change => change.NewNode.Name == "p");

        var detail = table.Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.PartitionOfSchemaName));
        Assert.AreEqual("a", detail.OldValue);
        Assert.AreEqual("b", detail.NewValue);
    }

    private static SemanticObjectModification<TableDefinition> TableChange(DiffResult result) => result.ModifiedTables.Single();

    private static DatabaseModel WithMissingConstraint(DatabaseModel model, bool withoutCluster)
    {
        model.Tables = model.Tables.ToDictionary(
            static entry => entry.Key,
            entry => entry.Value with { ConstraintKeys = ["public.t.missing"], WithoutCluster = withoutCluster },
            StringComparer.OrdinalIgnoreCase);
        return model;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

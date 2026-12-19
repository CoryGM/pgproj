using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

[TestClass]
public sealed class ColumnRenameDiffTests
{
    [TestMethod]
    public void RenamedColumnIsPairedAsModifiedInsteadOfAddAndRemove()
    {
        var oldModel = CreateModel(CreateTable("public.orders", "orders", "public",
            [CreateColumn("legacy_name", "public.orders.legacy_name")]));

        var newModel = CreateModel(CreateTable("public.orders", "orders", "public",
            [CreateColumn("display_name", "public.orders.display_name", renamedFrom: "legacy_name")]));

        var result = new DiffEngine().Execute(oldModel, newModel);

        Assert.HasCount(1, result.ModifiedTables);
        var change = result.ModifiedTables[0];

        Assert.IsFalse(
            result.AddedColumns.Any(c => c.Name == "display_name"),
            "No column should be reported as added when a rename annotation pairs it with the old column.");
        Assert.IsFalse(
            result.RemovedColumns.Any(c => c.Name == "legacy_name"),
            "No column should be reported as removed when a rename annotation pairs it with the old column.");
        Assert.IsTrue(
            change.Details.Any(static d =>
                d.PropertyName == "ModifiedColumns"
                && (d.NewValue ?? string.Empty).Contains("display_name")),
            "Renamed column 'display_name' should be flagged as modified.");
    }

    [TestMethod]
    public void AColumnRenamedFromOneTheProjectKeepsIsAddedAsPublishAddsIt()
    {
        // G-458: diff showed a rename (Name: 'a' -> 'b') while publish added b and kept a.
        var live = Build("CREATE TABLE public.t (id int PRIMARY KEY, a int, CONSTRAINT t_key UNIQUE (a));");
        var project = Build("CREATE TABLE public.t (id int PRIMARY KEY, a int,\n    -- @renamed-from: a\n    b int, CONSTRAINT t_key UNIQUE (a));");

        var changes = new DiffEngine().Diff(live, project);

        Assert.IsFalse(changes.Modified.Any(static change => change.Details.Any(static detail => detail.PropertyName == nameof(ColumnDefinition.Name))), "No rename.");
        Assert.IsTrue(changes.Added.Any(static change => change.NodeId == "public.t.b"), string.Join(", ", changes.Added.Select(static change => change.NodeId)));
        Assert.IsEmpty(changes.Removed);
    }

    [TestMethod]
    public void AColumnRenamedFromOneTheProjectDropsIsStillARename()
    {
        var live = Build("CREATE TABLE public.t (id int PRIMARY KEY, a int);");
        var project = Build("CREATE TABLE public.t (id int PRIMARY KEY,\n    -- @renamed-from: a\n    b int);");

        var changes = new DiffEngine().Diff(live, project);

        var rename = changes.Modified.SelectMany(static change => change.Details).Single(static detail => detail.PropertyName == nameof(ColumnDefinition.Name));
        Assert.AreEqual("a", rename.OldValue);
        Assert.AreEqual("b", rename.NewValue);
        Assert.IsEmpty(changes.Added);
        Assert.IsEmpty(changes.Removed);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static DatabaseModel CreateModel(TableDefinition table)
        => DatabaseModel.Empty with
        {
            Tables = new Dictionary<string, TableDefinition>(StringComparer.OrdinalIgnoreCase)
            {
                [table.Key] = table,
            },
        };

    private static TableDefinition CreateTable(string key, string name, string? schemaName, IReadOnlyList<ColumnDefinition> columns)
        => new(key, name, schemaName, columns, [], [], [], [], [], [], [], [], []);

    private static ColumnDefinition CreateColumn(string name, string key, string? renamedFrom = null)
        => new(key, name, null, null, "text", "text", true, null, false, null, null, null,
            [], [], [], [], [], [], [], [],
            null, false, renamedFrom);
}

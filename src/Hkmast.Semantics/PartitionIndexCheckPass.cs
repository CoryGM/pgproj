namespace Hkmast.Semantics;

/// <summary>
/// The partition indexes a project attaches to a partitioned table's index (<c>ALTER INDEX parent ATTACH PARTITION child</c>, G-414), checked once the model is built.
/// <list type="bullet">
/// <item><description>What PostgreSQL refuses is an error (the owner's decision Q10): a parent the project does not have; a child whose table is not a partition of the
/// parent's table; two children of one parent on one partition; and a child that is not equivalent to its parent: other keys (matched by column name, an expression by its
/// comparison form), another access method, uniqueness, <c>INCLUDE</c> list, predicate, operator class, or collation.</description></item>
/// <item><description>An index <c>ON ONLY</c> the parent that the indexes of some partitions are attached to, but not all, is deployed as written and stays invalid in
/// PostgreSQL: a warning names the partitions left without an index (Q5). An index <c>ON ONLY</c> with nothing attached is G-412's case and is not warned about.</description></item>
/// </list>
/// </summary>
internal sealed class PartitionIndexCheckPass
{
    public void Execute(DatabaseModel model)
    {
        // Stryker disable once statement : the pass is internal and SemanticPipeline, its only caller, never passes null
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        var children = model.Indexes.Values
            .Where(static index => index.AttachedTo is not null)
            .OrderBy(static index => index.Key, StringComparer.Ordinal)
            .ToArray();
        if (children.Length == 0)
        {
            return;
        }

        var valid = new List<IndexDefinition>();
        foreach (var child in children)
        {
            var statement = $"ALTER INDEX {DatabaseModel.ShownKey(child.AttachedTo!)} ATTACH PARTITION {DatabaseModel.ShownKey(child.Key)}";
            if (!model.Indexes.TryGetValue(child.AttachedTo!, out var parent))
            {
                diagnostics.Add(SemanticDiagnostics.Error(
                    $"{statement}: the project declares no index {DatabaseModel.ShownKey(child.AttachedTo!)} to attach it to.",
                    child.Location,
                    nameof(PartitionIndexCheckPass)));
                continue;
            }

            var childTable = TableKey(child);
            var parentTable = TableKey(parent);
            if (!model.Tables.TryGetValue(childTable, out var table) || PartitionParentKey(table) is not { } partitionOf
                || !Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(partitionOf, parentTable))
            {
                diagnostics.Add(SemanticDiagnostics.Error(
                    $"{statement}: {DatabaseModel.ShownKey(childTable)} is not a partition of {DatabaseModel.ShownKey(parentTable)}, so PostgreSQL refuses to attach its index to that table's index.",
                    child.Location,
                    nameof(PartitionIndexCheckPass)));
                continue;
            }

            if (PartitionIndexEquivalence.Difference(parent, child) is { } difference)
            {
                diagnostics.Add(SemanticDiagnostics.Error(
                    $"{statement}: the index is not equivalent to the one it is attached to ({difference}), so PostgreSQL refuses to attach it. A partition's index must have the parent index's keys, access method, uniqueness, INCLUDE columns, predicate, operator classes, and collations.",
                    child.Location,
                    nameof(PartitionIndexCheckPass)));
                continue;
            }

            valid.Add(child);
        }

        foreach (var group in valid.GroupBy(child => (child.AttachedTo!, TableKey(child))).Where(static group => group.Count() > 1))
        {
            var names = group.Select(static child => DatabaseModel.ShownKey(child.Key)).ToArray();
            diagnostics.Add(SemanticDiagnostics.Error(
                $"The indexes {string.Join(" and ", names)} of the partition {DatabaseModel.ShownKey(group.Key.Item2)} are both attached to {DatabaseModel.ShownKey(group.Key.Item1)}; PostgreSQL attaches one index of each partition to a parent index.",
                // Stryker disable once linq : a group has at least two children, so it always has a first
                group.First().Location,
                nameof(PartitionIndexCheckPass)));
        }

        foreach (var parent in model.Indexes.Values.Where(static index => index.IsOnly).OrderBy(static index => index.Key, StringComparer.Ordinal))
        {
            var attached = valid.Where(child => Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(child.AttachedTo, parent.Key)).Select(TableKey).ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);
            if (attached.Count == 0)
            {
                continue;
            }

            var parentTable = TableKey(parent);
            var uncovered = model.Tables.Values
                .Where(table => PartitionParentKey(table) is { } of && Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(of, parentTable) && !attached.Contains(table.Key))
                .Select(static table => DatabaseModel.ShownKey(table.Key))
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (uncovered.Length > 0)
            {
                diagnostics.Add(SemanticDiagnostics.Warning(
                    $"The index {DatabaseModel.ShownKey(parent.Key)} is created ON ONLY {DatabaseModel.ShownKey(parentTable)} and the indexes of some partitions are attached to it, but not of {(uncovered.Length == 1 ? "the partition" : "the partitions")} {string.Join(", ", uncovered)}: "
                    + $"it is deployed as written, and PostgreSQL keeps it invalid{(parent.IsUnique ? " (and its uniqueness is not enforced there)" : string.Empty)} until an index of each partition is attached to it.",
                    parent.Location,
                    nameof(PartitionIndexCheckPass)));
            }
        }
    }

    /// <summary>The key of the table a partitioned table's partition belongs to; null for a table that is not a partition.</summary>
    internal static string? PartitionParentKey(TableDefinition table)
        // Stryker disable once nullcoalescing : the parser gives every PARTITION OF its parent's schema (DefaultSchema.Apply), so the table's own is never needed (the other two forms are caught by PartitionIndexCheckSemanticsTests)
        => table.PartitionOfTableName is { } parent ? DatabaseModel.CreateKey(table.PartitionOfSchemaName ?? table.SchemaName, parent) : null;

    private static string TableKey(IndexDefinition index)
        // Stryker disable once string : an index always has a table (the parser and the live read both set it), so the fallback is never used
        => DatabaseModel.CreateKey(index.SchemaName, index.TableName ?? string.Empty);
}

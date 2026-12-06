using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy;

/// <summary>
/// Partition indexes attached to a partitioned table's index (G-414). PostgreSQL ties such an index to its parent: it refuses <c>DROP INDEX</c> of it (the parent requires
/// it), drops it with its parent or its table, and makes one itself, as a clone of the parent's, on a partition created under an existing parent index. So a live attached
/// index is never dropped on its own: it goes with its parent or its partition, and one the project keeps is created again after a parent dropped above. One the project
/// changes so that it has to be built again takes its parent with it. An index on a partition this publish creates under an existing parent is the clone, renamed from the
/// name PostgreSQL gives it. A live index the project attaches is attached in place (<see cref="AlterOperation"/>), one it attaches to another parent is refused, and a
/// parent left invalid with every partition covered is made valid by attaching an attached index again (Q11).
/// </summary>
public sealed partial class ScriptGenerator
{
    /// <summary>
    /// Refuses moving a live attached index to another parent (Q7), which PostgreSQL cannot do: it has no <c>DETACH</c> for an index. The change is taken out of
    /// <paramref name="modifiedByNodeId"/>.
    /// </summary>
    private static void RefuseReattachedPartitionIndexes(
        List<SqlOperation> operations, Dictionary<string, ModifiedChange> modifiedByNodeId, IReadOnlyDictionary<string, RemovedChange> removedByNodeId, DependencyGraph graph)
    {
        // An old parent this publish drops (removed, rebuilt by its own change, or with its table; or one it is attached to in turn) takes the index with it, which is
        // then created again under its new parent (review finding 4).
        var modifiedByOldKey = modifiedByNodeId.Values.Where(static change => change.OldNode is IndexDefinition)
            .GroupBy(static change => ((IndexDefinition)change.OldNode).Key, SqlIdentifiers.NameComparer)
            .ToDictionary(static group => group.Key, static group => group.First(), SqlIdentifiers.NameComparer);
        bool IsDropped(string? indexKey, int depth)
            => indexKey is not null && depth < 32 && graph.ReplacedIndexes.TryGetValue(indexKey, out var live)
                && (removedByNodeId.ContainsKey(indexKey)
                    || removedByNodeId.ContainsKey(DatabaseModel.CreateKey(live.SchemaName, live.TableName ?? string.Empty))
                    || (modifiedByOldKey.TryGetValue(indexKey, out var change) && IsDropAndRecreateObject(change))
                    || IsDropped(live.AttachedTo, depth + 1));

        foreach (var modified in modifiedByNodeId.Values.ToList())
        {
            if (modified is { OldNode: IndexDefinition { AttachedTo: { } oldParent } oldIndex, NewNode: IndexDefinition { AttachedTo: { } newParent } }
                && !SqlIdentifiers.NameComparer.Equals(oldParent, newParent)
                && !IsDropped(oldParent, 0))
            {
                modifiedByNodeId.Remove(modified.NodeId);
                operations.Add(new BlockedOperation
                {
                    NodeId = modified.NodeId,
                    NodeKind = modified.NodeKind,
                    Message = $"{oldIndex.Key} is attached to the index {DatabaseModel.ShownKey(oldParent)} in the database, and the project attaches it to {DatabaseModel.ShownKey(newParent)}: "
                        + "PostgreSQL cannot detach a partition's index from the index it is attached to. Drop the partition's index or the parent index yourself, or attach it as the database has it.",
                });
            }
        }
    }

    /// <summary>
    /// A live partitioned table's index left invalid that the project wants valid (or whole, from <c>ON ONLY</c>) is made so in place when, after this publish, every
    /// partition of its table has an index attached to it (Q11): one the project attaches, or a live attached one that stays. PostgreSQL marks it valid when the last
    /// partition's index is attached; when none is attached in this publish, an attached one is attached again, which the probe showed validates it on PostgreSQL 14 to
    /// 18. The change loses those details here (dropped from <paramref name="modifiedByNodeId"/> when nothing else changes), and the statements to run after the
    /// creates are returned. One that cannot be covered is left to be dropped and created again (G-412).
    /// </summary>
    private static List<SqlOperation> ValidatePartitionedIndexesInPlace(DependencyGraph graph, Dictionary<string, ModifiedChange> modifiedByNodeId, IReadOnlyDictionary<string, RemovedChange> removedByNodeId)
    {
        var revalidations = new List<SqlOperation>();
        var newIndexes = TargetIndexes(graph);
        var newTables = graph.Nodes.Values.Where(node => graph.IsTargetNode(node.NodeId)).Select(static node => node.SemanticNode).OfType<TableDefinition>().ToList();
        foreach (var modified in modifiedByNodeId.Values.OrderBy(static change => change.NodeId, StringComparer.Ordinal).ToList())
        {
            if (modified is not { OldNode: IndexDefinition oldIndex, NewNode: IndexDefinition newIndex }
                || !modified.Details.Any(static detail => detail.PropertyName is nameof(IndexDefinition.IsOnly) or nameof(IndexDefinition.IsValid))
                || !newIndex.IsValid)
            {
                continue;
            }

            var tableKey = DatabaseModel.CreateKey(newIndex.SchemaName, newIndex.TableName ?? string.Empty);
            var partitions = newTables.Where(table => table.PartitionOfTableName is not null
                && SqlIdentifiers.NameComparer.Equals(DatabaseModel.CreateKey(table.PartitionOfSchemaName ?? table.SchemaName, table.PartitionOfTableName), tableKey)).ToList();
            var attachedInPublish = false;
            IndexDefinition? surviving = null;
            var covered = true;
            foreach (var partition in partitions)
            {
                var partitionKey = DatabaseModel.CreateKey(partition.SchemaName, partition.Name);
                var declared = newIndexes.Values.FirstOrDefault(index => SqlIdentifiers.NameComparer.Equals(index.AttachedTo, newIndex.Key) && SqlIdentifiers.NameComparer.Equals(DatabaseModel.CreateKey(index.SchemaName, index.TableName ?? string.Empty), partitionKey));
                var live = graph.ReplacedIndexes.Values.FirstOrDefault(index => SqlIdentifiers.NameComparer.Equals(index.AttachedTo, oldIndex.Key) && SqlIdentifiers.NameComparer.Equals(DatabaseModel.CreateKey(index.SchemaName, index.TableName ?? string.Empty), partitionKey)
                    && !removedByNodeId.ContainsKey(index.Key));
                // A live index attached on this partition stays attached, whether the project names it so, renames it (Q6, review finding 5), or leaves it alone (Q1);
                // it is attached again under the name it has after this publish's renames.
                if (live is not null)
                {
                    surviving ??= declared ?? live;
                }
                else if (declared is not null)
                {
                    attachedInPublish = true;
                }
                else
                {
                    covered = false;
                }
            }

            if (!covered || partitions.Count == 0)
            {
                continue;
            }

            var remaining = modified.Details.Where(static detail => detail.PropertyName is not (nameof(IndexDefinition.IsOnly) or nameof(IndexDefinition.IsValid))).ToList();
            // One that changes otherwise too is dropped and created again: its attached indexes go with it, so none is attached again.
            if (remaining.Count > 0 && IsDropAndRecreateObject(modified with { Details = remaining }))
            {
                continue;
            }

            if (remaining.Count == 0)
            {
                modifiedByNodeId.Remove(modified.NodeId);
            }
            else
            {
                modifiedByNodeId[modified.NodeId] = modified with { Details = remaining };
            }

            if (!attachedInPublish && surviving is not null)
            {
                revalidations.Add(new PreservedStatementOperation
                {
                    NodeId = modified.NodeId,
                    NodeKind = modified.NodeKind,
                    Statement = CommentSqlHelper.GenerateAttachPartitionIndex(newIndex.SchemaName, newIndex.Name, surviving.SchemaName, surviving.Name),
                    Reason = $"{DatabaseModel.ShownKey(newIndex.Key)} is invalid while every partition has an index attached to it: attaching one again makes PostgreSQL validate it.",
                });
            }
        }

        return revalidations;
    }

    /// <summary>
    /// The live attached indexes PostgreSQL drops with their parent index or their table in this publish, added to <paramref name="cascaded"/> so no <c>DROP INDEX</c> of
    /// their own is written (PostgreSQL refuses one; defect 1). Each the project keeps is created again after (a reason in <paramref name="supportReasons"/>); and a
    /// live attached index the project changes so that it is built again takes its parent with it, repeated until nothing more is added.
    /// </summary>
    private static void CascadePartitionIndexDrops(
        DependencyGraph graph,
        Dictionary<string, ModifiedChange> modifiedByNodeId,
        IReadOnlyDictionary<string, AddedChange> addedByNodeId,
        IReadOnlyDictionary<string, RemovedChange> removedByNodeId,
        HashSet<string> cascaded,
        Dictionary<string, string> supportReasons,
        Func<ModifiedChange, bool> recreates)
    {
        var liveIndexes = graph.ReplacedIndexes;
        if (!liveIndexes.Values.Any(static index => index.AttachedTo is not null))
        {
            return;
        }

        for (var changed = true; changed;)
        {
            changed = false;
            var modifiedByOldKey = modifiedByNodeId.Values.Where(static change => change.OldNode is IndexDefinition)
                .GroupBy(static change => ((IndexDefinition)change.OldNode).Key, SqlIdentifiers.NameComparer)
                .ToDictionary(static group => group.Key, static group => group.First(), SqlIdentifiers.NameComparer);
            var droppedTables = removedByNodeId.Values.Select(static change => change.Node).OfType<TableDefinition>().Select(static table => table.Key)
                .Concat(modifiedByNodeId.Values.Where(change => change.NewNode is TableDefinition && recreates(change)).Select(static change => change.NodeId))
                .ToHashSet(SqlIdentifiers.NameComparer);
            var dropped = liveIndexes.Values.Where(index => removedByNodeId.ContainsKey(index.Key)
                    || modifiedByOldKey.TryGetValue(index.Key, out var change) && recreates(change)
                    || droppedTables.Contains(DatabaseModel.CreateKey(index.SchemaName, index.TableName ?? string.Empty)))
                .Select(static index => index.Key)
                .ToHashSet(SqlIdentifiers.NameComparer);

            // Downward: what PostgreSQL drops with a dropped parent or table.
            for (var grew = true; grew;)
            {
                grew = false;
                foreach (var child in liveIndexes.Values.Where(index => index.AttachedTo is not null && !cascaded.Contains(index.Key)))
                {
                    var onDroppedTable = droppedTables.Contains(DatabaseModel.CreateKey(child.SchemaName, child.TableName ?? string.Empty));
                    if (!dropped.Contains(child.AttachedTo!) && !onDroppedTable)
                    {
                        continue;
                    }

                    dropped.Add(child.Key);
                    cascaded.Add(child.Key);
                    grew = true;
                    if (removedByNodeId.ContainsKey(child.Key) || onDroppedTable)
                    {
                        continue;
                    }

                    var change = modifiedByOldKey.GetValueOrDefault(child.Key);
                    var targetKey = change?.NodeId ?? child.Key;
                    if (addedByNodeId.ContainsKey(targetKey) || !graph.IsTargetNode(targetKey) || !graph.Nodes.TryGetValue(targetKey, out var targetNode) || targetNode.SemanticNode is not IndexDefinition target)
                    {
                        continue;
                    }

                    cascaded.Add(targetKey);
                    supportReasons.TryAdd(targetKey, $"PostgreSQL drops it with the index it is attached to, {DatabaseModel.ShownKey(child.AttachedTo!)}, which is dropped above");
                    modifiedByNodeId[targetKey] = change ?? new ModifiedChange { NodeId = targetKey, NodeKind = ChangeNodeKind.Index, OldNode = child, NewNode = target, Details = [] };
                    changed = true;
                }
            }

            // Upward: an attached index built again needs its parent dropped, since PostgreSQL drops it only with it.
            foreach (var (oldKey, change) in modifiedByOldKey)
            {
                if (!liveIndexes.TryGetValue(oldKey, out var child) || child.AttachedTo is not { } parentKey || dropped.Contains(parentKey) || !recreates(change)
                    || !graph.IsTargetNode(parentKey) || !graph.Nodes.TryGetValue(parentKey, out var parentNode) || parentNode.SemanticNode is not IndexDefinition parent
                    || !liveIndexes.TryGetValue(parentKey, out var liveParent))
                {
                    continue;
                }

                supportReasons.TryAdd(parentKey, $"its partition's index {DatabaseModel.ShownKey(change.NodeId)} is built again, and PostgreSQL drops an index attached to another only with it");
                if (!modifiedByNodeId.ContainsKey(parentKey))
                {
                    modifiedByNodeId[parentKey] = new ModifiedChange { NodeId = parentKey, NodeKind = ChangeNodeKind.Index, OldNode = liveParent, NewNode = parent, Details = [] };
                }

                if (!removedByNodeId.ContainsKey(oldKey) && !droppedTables.Contains(DatabaseModel.CreateKey(child.SchemaName, child.TableName ?? string.Empty)))
                {
                    cascaded.Add(oldKey);
                    cascaded.Add(change.NodeId);
                }

                changed = true;
            }
        }
    }

    /// <summary>
    /// A live partition's index attached to nothing that the project keeps so, and that is equivalent to a whole index this publish creates on a table it is a partition of
    /// (at any depth), is dropped before that index and created again after it (G-422): PostgreSQL's <c>CREATE INDEX</c> on the partitioned table would adopt it as its own
    /// index on the partition, and leave the parent invalid where it was <c>ON ONLY</c>. A reason in <paramref name="supportReasons"/>; the dependency graph creates it
    /// after the parent.
    /// </summary>
    private static void RebuildAdoptablePartitionIndexes(
        DependencyGraph graph,
        Dictionary<string, ModifiedChange> modifiedByNodeId,
        IReadOnlyDictionary<string, AddedChange> addedByNodeId,
        IReadOnlyDictionary<string, RemovedChange> removedByNodeId,
        Dictionary<string, string> supportReasons,
        Func<ModifiedChange, bool> recreates)
    {
        var targetTables = graph.Nodes.Values.Where(node => graph.IsTargetNode(node.NodeId) && node.SemanticNode is TableDefinition)
            .Select(static node => (TableDefinition)node.SemanticNode)
            .GroupBy(static table => table.Key, SqlIdentifiers.NameComparer)
            .ToDictionary(static group => group.Key, static group => group.First(), SqlIdentifiers.NameComparer);
        var targetIndexes = TargetIndexes(graph);
        var created = targetIndexes.Values
            .Where(index => !index.IsOnly && targetTables.TryGetValue(TableKey(index), out var table) && table.PartitionStrategy is not null
                && (addedByNodeId.ContainsKey(index.Key) || modifiedByNodeId.TryGetValue(index.Key, out var change) && recreates(change)))
            .ToArray();
        if (created.Length == 0)
        {
            return;
        }

        foreach (var live in graph.ReplacedIndexes.Values.Where(static index => index.AttachedTo is null).OrderBy(static index => index.Key, StringComparer.Ordinal))
        {
            if (removedByNodeId.ContainsKey(live.Key) || addedByNodeId.ContainsKey(live.Key)
                || (modifiedByNodeId.TryGetValue(live.Key, out var existing) && recreates(existing))
                || !targetIndexes.TryGetValue(live.Key, out var target) || target.AttachedTo is not null)
            {
                continue;
            }

            var ancestors = new HashSet<string>(SqlIdentifiers.NameComparer);
            for (var tableKey = TableKey(target);
                targetTables.TryGetValue(tableKey, out var table) && table.PartitionOfTableName is { } parentName
                    && ancestors.Add(DatabaseModel.CreateKey(table.PartitionOfSchemaName ?? table.SchemaName, parentName));)
            {
                tableKey = DatabaseModel.CreateKey(table.PartitionOfSchemaName ?? table.SchemaName, parentName);
            }

            if (created.FirstOrDefault(parent => ancestors.Contains(TableKey(parent)) && PartitionIndexEquivalence.AreEquivalent(parent, target)) is not { } adopting)
            {
                continue;
            }

            supportReasons.TryAdd(live.Key, $"the index {DatabaseModel.ShownKey(adopting.Key)} created on {DatabaseModel.ShownKey(TableKey(adopting))} would take it over as its own index on the partition, since it is equivalent and attached to nothing");
            modifiedByNodeId[live.Key] = existing ?? new ModifiedChange { NodeId = live.Key, NodeKind = ChangeNodeKind.Index, OldNode = live, NewNode = target, Details = [] };
        }

        static string TableKey(IndexDefinition index) => DatabaseModel.CreateKey(index.SchemaName, index.TableName ?? string.Empty);
    }

    /// <summary>
    /// Ties each partition's index this script creates to its parent (G-414): attached right after it is created, unless the parent's own <c>CREATE INDEX</c>, later,
    /// adopts it; on a partition this script creates under a parent index that exists by then, PostgreSQL makes it, so it is renamed from that parent's clone instead.
    /// A live index attached in place to a parent this script creates whole is not attached: the parent's <c>CREATE INDEX</c> adopts it (review finding 2).
    /// </summary>
    private static List<SqlOperation> AttachPartitionIndexCreates(List<SqlOperation> operations, DependencyGraph graph)
    {
        if (!operations.Any(static operation => operation is CreateOperation { Node: IndexDefinition { AttachedTo: not null } } or AlterOperation { Change.NewNode: IndexDefinition { AttachedTo: not null } }))
        {
            return operations;
        }

        var newIndexes = TargetIndexes(graph);
        var createdIndexes = operations.OfType<CreateOperation>().Select(static create => create.Node).OfType<IndexDefinition>()
            .GroupBy(static index => index.Key, SqlIdentifiers.NameComparer).ToDictionary(static group => group.Key, static group => group.First(), SqlIdentifiers.NameComparer);
        var createdTables = operations.OfType<CreateOperation>().Select(static create => create.Node).OfType<TableDefinition>().Select(static table => table.Key).ToHashSet(SqlIdentifiers.NameComparer);
        var cloned = new Dictionary<string, IndexDefinition>(SqlIdentifiers.NameComparer);
        var result = new List<SqlOperation>(operations.Count);
        foreach (var operation in operations)
        {
            if (operation is AlterOperation { Change: { OldNode: IndexDefinition { AttachedTo: null }, NewNode: IndexDefinition { AttachedTo: { } adoptingKey } } change } alter
                && createdIndexes.TryGetValue(adoptingKey, out var adopting) && !adopting.IsOnly
                && change.Details.Any(static detail => detail.PropertyName == nameof(IndexDefinition.AttachedTo)))
            {
                var details = change.Details.Where(static detail => detail.PropertyName != nameof(IndexDefinition.AttachedTo)).ToList();
                if (details.Count > 0)
                {
                    result.Add(alter with { Change = change with { Details = details } });
                }

                continue;
            }

            if (operation is not CreateOperation { Node: IndexDefinition { AttachedTo: { } parentKey } index } create || !newIndexes.TryGetValue(parentKey, out var parent))
            {
                result.Add(operation);
                continue;
            }

            var tableKey = DatabaseModel.CreateKey(index.SchemaName, index.TableName ?? string.Empty);
            var existingParent = !createdIndexes.ContainsKey(parentKey) && graph.ReplacedIndexes.TryGetValue(parentKey, out var liveParent) ? liveParent : cloned.GetValueOrDefault(parentKey);
            if (createdTables.Contains(tableKey) && existingParent is not null)
            {
                cloned[index.Key] = index;
                result.Add(create with { CloneOf = existingParent });
                continue;
            }

            var adopted = createdIndexes.TryGetValue(parentKey, out var createdParent) && !createdParent.IsOnly;
            result.Add(adopted ? create : create with { AttachParent = parent });
        }

        return result;
    }

    /// <summary>The key elements PostgreSQL names a clone of <paramref name="index"/> from: those it was declared with, or its columns; null for an expression read without its tree.</summary>
    private static IReadOnlyList<IndexKeyElementNode>? CloneKeys(IndexDefinition index)
        => index.DeclarationNode?.KeyElements is { Count: > 0 } declared && declared.Count == index.KeyElements.Count
            ? declared
            : index.KeyElements.All(static element => element.Name is not null)
                ? index.KeyElements.Select(static element => new IndexKeyElementNode(element.Name, null, null, null, [], false, null)).ToList()
                : null;

    private static Dictionary<string, IndexDefinition> TargetIndexes(DependencyGraph graph)
        => graph.Nodes.Values.Where(node => graph.IsTargetNode(node.NodeId) && node.SemanticNode is IndexDefinition)
            .ToDictionary(static node => node.NodeId, static node => (IndexDefinition)node.SemanticNode, SqlIdentifiers.NameComparer);
}

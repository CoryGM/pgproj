using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy;

/// <summary>
/// The defaults of partitions and inheritance children around a change to their parent's (G-432). PostgreSQL carries <c>ALTER TABLE parent ALTER COLUMN c SET DEFAULT</c>
/// and <c>DROP DEFAULT</c> down to every child, also to one whose default is its own.
/// </summary>
public sealed partial class ScriptGenerator
{
    /// <summary>
    /// The statements that give a child back the default it has in the database and the project, where an alter of a table above it changes that table's default to
    /// another. The parent's statement is not written <c>ONLY</c>: a partition the project does not have (one a job creates) keeps taking its parent's default. A
    /// child whose own default changes is altered after its parent anyway.
    /// </summary>
    private static List<SqlOperation> RestoreChildDefaults(IEnumerable<ModifiedChange> modifiedChanges, DependencyGraph graph)
    {
        var result = new List<SqlOperation>();
        var children = LiveChildren(graph);
        if (children.Count == 0)
        {
            return result;
        }

        var restored = new HashSet<(string Table, string Column)>();
        foreach (var modified in modifiedChanges.OrderBy(static change => change.NodeId, StringComparer.Ordinal))
        {
            var oldParent = modified.OldNode as TableDefinition;
            var newParent = modified.NewNode as TableDefinition;
            // Stryker disable once logical : a modified change pairs two tables or two nodes of another kind, never one of each, so either both are null or neither and
            // the first || cannot be told from &&; the last one is covered (a change of another kind would be read as a table's)
            if (oldParent is null || newParent is null || !children.ContainsKey(oldParent.Key))
            {
                continue;
            }

            var changed = newParent.Columns
                .Select(column => (New: column, Old: LiveColumn(oldParent, column)))
                // One that a table above both added, which this table gives its own default (G-441): the tables below it have none of theirs yet.
                .Where(pair => pair.Old is null
                    ? ColumnOf(KeptParents(oldParent, newParent, graph), pair.New.Name) is { } above && HasPlainDefault(pair.New) && !SameDefault(above, pair.New)
                    : WritesDefault(pair.Old, pair.New) || SetsChildDefaultsAside(pair.Old, pair.New))
                .ToArray();
            // Stryker disable once statement,block : with no changed column the loop below writes nothing
            if (changed.Length == 0)
            {
                continue;
            }

            foreach (var oldChild in Descendants(oldParent.Key, children).OrderBy(static table => table.Key, StringComparer.Ordinal))
            {
                var newChild = graph.IsTargetNode(oldChild.Key) ? graph.Nodes.GetValueOrDefault(oldChild.Key)?.SemanticNode as TableDefinition : null;
                if (newChild is null)
                {
                    continue;
                }

                foreach (var (parentColumn, oldParentColumn) in changed)
                {
                    var newColumn = newChild.Columns.FirstOrDefault(column => SqlIdentifiers.NameComparer.Equals(column.Name, parentColumn.Name));
                    // Stryker disable once linq : a live table below a parent has every column of that parent (PostgreSQL keeps them in step), so the column is found
                    var oldColumn = oldParentColumn is null ? newColumn : oldChild.Columns.FirstOrDefault(column => SqlIdentifiers.NameComparer.Equals(column.Name, oldParentColumn.Name));
                    if (newColumn is null || oldColumn is null || !HasPlainDefault(newColumn) || !HasPlainDefault(oldColumn)
                        || SameDefault(parentColumn, newColumn) || !SameDefault(oldColumn, newColumn) || !restored.Add((newChild.Key, newColumn.Name)))
                    {
                        continue;
                    }

                    var action = string.IsNullOrWhiteSpace(newColumn.RawDefaultExpression) ? "DROP DEFAULT" : $"SET DEFAULT {newColumn.RawDefaultExpression}";
                    result.Add(new PreservedStatementOperation
                    {
                        NodeId = newChild.Key,
                        NodeKind = ChangeNodeKind.Table,
                        Statement = $"ALTER TABLE ONLY {EnumSwapSql.Qualify(newChild.SchemaName, newChild.Name)} ALTER COLUMN {EnumSwapSql.Quote(newColumn.Name)} {action}",
                        Reason = $"{DatabaseModel.ShownKey(newChild.Key)} keeps its own default for {newColumn.Name}: {(oldParentColumn is null || WritesDefault(oldParentColumn, parentColumn) ? $"PostgreSQL gave it the new one of {DatabaseModel.ShownKey(newParent.Key)} above" : "it was set aside above")}.",
                    });
                }
            }
        }

        return result;
    }

    /// <summary>
    /// The statements that set a child's own default aside while an alter of a table above it changes the column's type (G-435): PostgreSQL converts each child's
    /// default with the column, and refuses the change when there is no cast (<c>text</c> to an enum). A parent with a default has it dropped first (G-391), which
    /// reaches the children, so this is for a parent without one. The default is set again by the child's alter when it changes, and by
    /// <see cref="RestoreChildDefaults"/> otherwise.
    /// </summary>
    private static IEnumerable<SqlOperation> SetChildDefaultsAside(IEnumerable<ModifiedChange> modifiedChanges, DependencyGraph graph)
    {
        var children = LiveChildren(graph);
        var setAside = new HashSet<(string Table, string Column)>();
        foreach (var modified in modifiedChanges.OrderBy(static change => change.NodeId, StringComparer.Ordinal))
        {
            var oldParent = modified.OldNode as TableDefinition;
            var newParent = modified.NewNode as TableDefinition;
            // Stryker disable once logical : a modified change pairs two tables or two nodes of another kind, never one of each, so either both are null or neither and
            // the first || cannot be told from &&; the last one is covered (a change of another kind would be read as a table's)
            if (oldParent is null || newParent is null || !children.ContainsKey(oldParent.Key))
            {
                continue;
            }

            foreach (var column in newParent.Columns)
            {
                var oldColumn = LiveColumn(oldParent, column);
                if (oldColumn is null || !SetsChildDefaultsAside(oldColumn, column))
                {
                    continue;
                }

                foreach (var child in Descendants(oldParent.Key, children).OrderBy(static table => table.Key, StringComparer.Ordinal))
                {
                    // Stryker disable once linq : a live table below a parent has every column of that parent (PostgreSQL keeps them in step), so the column is found
                    if (graph.IsTargetNode(child.Key)
                        && child.Columns.FirstOrDefault(own => SqlIdentifiers.NameComparer.Equals(own.Name, oldColumn.Name)) is { } own
                        && HasPlainDefault(own) && !string.IsNullOrWhiteSpace(own.RawDefaultExpression) && setAside.Add((child.Key, own.Name)))
                    {
                        yield return new PreservedStatementOperation
                        {
                            NodeId = child.Key,
                            NodeKind = ChangeNodeKind.Table,
                            Statement = $"ALTER TABLE ONLY {EnumSwapSql.Qualify(child.SchemaName, child.Name)} ALTER COLUMN {EnumSwapSql.Quote(own.Name)} DROP DEFAULT",
                            Reason = $"{DatabaseModel.ShownKey(child.Key)}'s own default for {own.Name} is set aside while the type of {DatabaseModel.ShownKey(newParent.Key)}.{column.Name} changes.",
                        };
                    }
                }
            }
        }
    }

    /// <summary>Whether a parent's column changes type with no default of its own to drop first.</summary>
    private static bool SetsChildDefaultsAside(ColumnDefinition oldColumn, ColumnDefinition newColumn)
        => HasPlainDefault(oldColumn) && HasPlainDefault(newColumn) && string.IsNullOrWhiteSpace(oldColumn.RawDefaultExpression)
            && !string.Equals(oldColumn.GetComparableTypeSignature(), newColumn.GetComparableTypeSignature(), StringComparison.Ordinal);

    private static Dictionary<string, List<TableDefinition>> LiveChildren(DependencyGraph graph)
    {
        var children = new Dictionary<string, List<TableDefinition>>(SqlIdentifiers.NameComparer);
        foreach (var table in graph.ReplacedTables.Values)
        {
            foreach (var parentKey in LiveParents(table))
            {
                if (!children.TryGetValue(parentKey, out var list))
                {
                    children[parentKey] = list = [];
                }

                list.Add(table);
            }
        }

        return children;
    }

    private static ColumnDefinition? LiveColumn(TableDefinition live, ColumnDefinition column)
        => live.Columns.FirstOrDefault(old => SqlIdentifiers.NameComparer.Equals(old.Name, column.Name))
            ?? (column.RenamedFrom is { } before ? live.Columns.FirstOrDefault(old => SqlIdentifiers.NameComparer.Equals(old.Name, before)) : null);

    /// <summary>Whether <see cref="AlterOperation"/> writes a default for the column: a changed one, or one set aside around a change of type (G-391).</summary>
    private static bool WritesDefault(ColumnDefinition oldColumn, ColumnDefinition newColumn)
        => HasPlainDefault(oldColumn) && HasPlainDefault(newColumn)
            && (!SameDefault(oldColumn, newColumn)
                || (!string.IsNullOrWhiteSpace(oldColumn.RawDefaultExpression)
                    && !string.Equals(oldColumn.GetComparableTypeSignature(), newColumn.GetComparableTypeSignature(), StringComparison.Ordinal)));

    private static bool HasPlainDefault(ColumnDefinition column) => !column.IsGenerated && string.IsNullOrWhiteSpace(column.IdentityGeneration);

    private static bool SameDefault(ColumnDefinition one, ColumnDefinition other)
    {
        var (first, second) = ColumnDefinition.GetComparableDefaultExpressions(one, other);
        return string.Equals(first, second, StringComparison.Ordinal);
    }

    // Stryker disable once linq : PostgreSQL refuses INHERITS on a partition, so a partition's list of other parents is empty and the order of the two is the same
    private static IEnumerable<string> LiveParents(TableDefinition table)
        => table.PartitionOfTableName is { } parent
            ? table.InheritsFrom.Append(DatabaseModel.CreateKey(
                // Stryker disable once nullcoalescing : a partition's parent schema is always resolved (by the search path, or by the live read), so the fallback is never
                // taken; the forms that use the partition's own schema are covered by ChildDefaultRestoreDeployTests
                table.PartitionOfSchemaName ?? table.SchemaName, parent))
            : table.InheritsFrom;

    private static IEnumerable<TableDefinition> Descendants(string parentKey, Dictionary<string, List<TableDefinition>> children)
    {
        var seen = new HashSet<string>(SqlIdentifiers.NameComparer);
        var pending = new Queue<string>([parentKey]);
        while (pending.TryDequeue(out var key))
        {
            foreach (var child in children.GetValueOrDefault(key) ?? [])
            {
                if (seen.Add(child.Key))
                {
                    pending.Enqueue(child.Key);
                    yield return child;
                }
            }
        }
    }
}

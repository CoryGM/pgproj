using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy;

/// <summary>
/// The columns a table has from the tables above it: what a parent's alter does to its children's columns, so that the children's own alters and data are right.
/// </summary>
public sealed partial class ScriptGenerator
{
    /// <summary>
    /// The modified tables with each column that a kept parent also has renamed as the parent says (G-436, G-441): PostgreSQL carries a rename to the partitions and
    /// children, which need not repeat it. An annotation whose rename was made before (the live child has the new name) is left out.
    /// </summary>
    private static ModifiedChange[] WithParentRenames(ModifiedChange[] modifiedChanges, DependencyGraph graph)
        => modifiedChanges.Select(change =>
        {
            if (change is not { OldNode: TableDefinition oldTable, NewNode: TableDefinition newTable } || KeptParents(oldTable, newTable, graph) is not { Count: > 0 } parents)
            {
                return change;
            }

            var changed = false;
            var columns = newTable.Columns.Select(column =>
            {
                if (ColumnOf(parents, column.Name) is not { } parentColumn)
                {
                    return column;
                }

                var renamedFrom = oldTable.Columns.Any(live => SqlIdentifiers.NameComparer.Equals(live.Name, column.Name)) ? null : parentColumn.RenamedFrom;
                changed |= !string.Equals(renamedFrom, column.RenamedFrom, StringComparison.Ordinal);
                return column with { RenamedFrom = renamedFrom };
            }).ToArray();
            return changed ? change with { NewNode = newTable with { Columns = columns } } : change;
        }).ToArray();

    /// <summary>The project's tables that a table inherits from, or is a partition of, both in the database and in the project.</summary>
    private static IReadOnlyList<TableDefinition> KeptParents(TableDefinition oldTable, TableDefinition newTable, DependencyGraph graph)
    {
        var before = LiveParents(oldTable).ToHashSet(SqlIdentifiers.NameComparer);
        return LiveParents(newTable)
            .Where(key => before.Contains(key) && graph.IsTargetNode(key))
            .Select(key => graph.Nodes.TryGetValue(key, out var node) ? node.SemanticNode as TableDefinition : null)
            .OfType<TableDefinition>()
            .ToArray();
    }

    private static ColumnDefinition? ColumnOf(IEnumerable<TableDefinition> tables, string name)
        => tables.Select(table => ColumnOf(table, name)).FirstOrDefault(static column => column is not null);

    private static ColumnDefinition? ColumnOf(TableDefinition table, string name) => table.Columns.FirstOrDefault(column => SqlIdentifiers.NameComparer.Equals(column.Name, name));

    /// <summary>
    /// The statements that add a column to the children that list it themselves, before a table above them adds it, or adds it again with another generation expression:
    /// the furthest down first. A child that has the column already, and keeps it, has nothing to add.
    /// </summary>
    private static Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> FindColumnAddsInChildren(IReadOnlyList<ModifiedChange> modifiedChanges, DependencyGraph graph)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(SqlIdentifiers.NameComparer);
        var children = LiveChildren(graph);
        foreach (var change in modifiedChanges)
        {
            if (change is not { OldNode: TableDefinition oldTable, NewNode: TableDefinition newTable } || !children.ContainsKey(oldTable.Key) || oldTable.PartitionKeyElements.Count > 0)
            {
                continue;
            }

            var madeAgain = ColumnsMadeAgain(oldTable, newTable).Values.ToHashSet(SqlIdentifiers.NameComparer);
            var parents = KeptParents(oldTable, newTable, graph);
            var adds = new Dictionary<string, IReadOnlyList<string>>(SqlIdentifiers.NameComparer);
            foreach (var column in newTable.Columns.Where(column => ColumnOf(parents, column.Name) is null && (madeAgain.Contains(column.Name) || LiveColumn(oldTable, column) is null)))
            {
                var statements = new List<string>();
                Add(oldTable.Key, column.Name, statements);
                if (statements.Count > 0)
                {
                    adds[column.Name] = statements;
                }
            }

            if (adds.Count > 0)
            {
                result[change.NodeId] = adds;
            }
        }

        return result;

        void Add(string table, string name, List<string> statements)
        {
            foreach (var child in (children.GetValueOrDefault(table) ?? []).OrderBy(static child => child.Key, StringComparer.Ordinal))
            {
                if (!graph.IsTargetNode(child.Key) || !graph.Nodes.TryGetValue(child.Key, out var node) || node.SemanticNode is not TableDefinition target
                    || !target.InheritsFrom.Contains(table, SqlIdentifiers.NameComparer) || ColumnOf(target, name) is not { } column)
                {
                    continue;
                }

                Add(child.Key, name, statements);
                if (column.InheritedFromTable is null && (LiveColumn(child, column) is not { } live || (live.IsGenerated && !AlterOperation.SameGeneration(live, column))))
                {
                    statements.Add($"ALTER TABLE {EnumSwapSql.Qualify(target.SchemaName, target.Name)} ADD COLUMN {CreateOperation.BuildColumnDefinitionSql(column with { GenerationIsInherited = false })};");
                }
            }
        }
    }

    /// <summary>
    /// The statements that drop a column of an <c>INHERITS</c> parent where a plain <c>DROP COLUMN</c> would do the wrong thing to a child, by the column's live name:
    /// <list type="bullet">
    /// <item>a child that only inherits the column and has it as its own in the project would lose its values (G-440), and so would one that stops inheriting;</item>
    /// <item>a child that lists a generated column too would keep it with the old expression when the parent's is dropped to be added again (G-441).</item>
    /// </list>
    /// <c>ALTER TABLE ONLY</c> leaves every child its column, which is then dropped from each child that should not have it.
    /// </summary>
    private static Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> FindColumnDropsByTable(
        IReadOnlyList<ModifiedChange> modifiedChanges,
        IReadOnlyDictionary<string, RemovedChange> removedByNodeId,
        DependencyGraph graph)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(SqlIdentifiers.NameComparer);
        var children = LiveChildren(graph);
        foreach (var change in modifiedChanges)
        {
            if (change is not { OldNode: TableDefinition { PartitionOfTableName: null } oldTable, NewNode: TableDefinition newTable } || !children.ContainsKey(oldTable.Key)
                || oldTable.PartitionKeyElements.Count > 0)
            {
                continue;
            }

            var madeAgain = ColumnsMadeAgain(oldTable, newTable);
            var gone = ColumnsNoLongerInTheWay(oldTable, newTable);
            var drops = new Dictionary<string, IReadOnlyList<string>>(SqlIdentifiers.NameComparer);
            foreach (var column in oldTable.Columns)
            {
                var again = madeAgain.TryGetValue(column.Name, out var newName);
                var stays = newTable.Columns.Any(after => SqlIdentifiers.NameComparer.Equals(after.Name, column.Name) || (after.RenamedFrom is { } from && SqlIdentifiers.NameComparer.Equals(from, column.Name)));
                if (!again && (stays || !gone.Contains(column.Name)))
                {
                    continue;
                }

                // A renamed column has its new name, on the children too, when it is dropped to be added again.
                var statements = new List<string>();
                if (Drop(oldTable, column.Name, newName ?? column.Name, again, statements))
                {
                    drops[column.Name] = statements;
                }
            }

            if (drops.Count > 0)
            {
                result[change.NodeId] = drops;
            }
        }

        return result;

        // Adds the statements that drop the column from the table and from what inherits it; true when that is not one plain DROP COLUMN.
        bool Drop(TableDefinition table, string liveName, string name, bool again, List<string> statements)
        {
            var below = new List<string>();
            var only = false;
            foreach (var child in (children.GetValueOrDefault(table.Key) ?? []).OrderBy(static child => child.Key, StringComparer.Ordinal))
            {
                // A removed table is dropped by now. One that has the column from another parent too keeps it from there.
                if (removedByNodeId.ContainsKey(child.Key) || ColumnOf(child, liveName) is not { } live
                    || child.InheritsFrom.Any(other => !SqlIdentifiers.NameComparer.Equals(other, table.Key) && graph.ReplacedTables.TryGetValue(other, out var parent) && ColumnOf(parent, liveName) is not null))
                {
                    continue;
                }

                var target = graph.IsTargetNode(child.Key) && graph.Nodes.TryGetValue(child.Key, out var node) ? node.SemanticNode as TableDefinition : null;
                if (target is not null && !target.InheritsFrom.Contains(table.Key, SqlIdentifiers.NameComparer))
                {
                    // Its own alter, which may come before or after this one, does what the project says.
                    only = true;
                    continue;
                }

                if (again)
                {
                    // The child's own expression, unchanged, is merged with the parent's new column as it is.
                    if (live.InheritedFromTable is null && target is not null && ColumnOf(target, name) is { } after && AlterOperation.SameGeneration(live, after))
                    {
                        continue;
                    }

                    only |= live.InheritedFromTable is null;
                }
                else if (live.InheritedFromTable is null)
                {
                    // PostgreSQL leaves a child the column it lists itself; the child's own alter drops it when the project does.
                    continue;
                }
                else if (target is not null && target.Columns.Any(after => after.InheritedFromTable is null
                    && (SqlIdentifiers.NameComparer.Equals(after.Name, liveName) || (after.RenamedFrom is { } from && SqlIdentifiers.NameComparer.Equals(from, liveName)))))
                {
                    // It becomes the child's own.
                    only = true;
                    continue;
                }

                only |= Drop(child, liveName, name, again, below);
            }

            statements.Add($"ALTER TABLE {(only ? "ONLY " : string.Empty)}{EnumSwapSql.Qualify(table.SchemaName, table.Name)} DROP COLUMN {EnumSwapSql.Quote(name)};");
            if (only)
            {
                statements.AddRange(below);
            }

            return only;
        }
    }
}

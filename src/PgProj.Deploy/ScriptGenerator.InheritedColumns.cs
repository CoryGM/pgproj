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

            // Stryker disable once boolean : a change made again with the same columns is the same change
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
            // Stryker disable once conditional : a change made again with the same columns is the same change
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
            var oldTable = change.OldNode as TableDefinition;
            var newTable = change.NewNode as TableDefinition;
            // Stryker disable once logical,equality : a modified change pairs two tables or two nodes of another kind, never one of each, so the first || cannot be told
            // from &&; and a partitioned table's children are partitions, which never list a column of their own to add (Add skips a table that does not inherit), so the
            // last test only saves the work
            if (oldTable is null || newTable is null || !children.ContainsKey(oldTable.Key) || oldTable.PartitionKeyElements.Count > 0)
            {
                continue;
            }

            var madeAgain = ColumnsMadeAgain(oldTable, newTable).Values.ToHashSet(SqlIdentifiers.NameComparer);
            var parents = KeptParents(oldTable, newTable, graph);
            var adds = new Dictionary<string, IReadOnlyList<string>>(SqlIdentifiers.NameComparer);
            foreach (var column in newTable.Columns.Where(column =>
                // Stryker disable once logical : a column a kept parent has is added by that parent's alter, not this one's, and an alter reads these statements only
                // for a column it adds; the other forms are covered
                ColumnOf(parents, column.Name) is null && (madeAgain.Contains(column.Name) || LiveColumn(oldTable, column) is null)))
            {
                var statements = new List<string>();
                Add(oldTable.Key, column.Name, statements);
                // Stryker disable once equality : an empty list of statements adds nothing
                if (statements.Count > 0)
                {
                    adds[column.Name] = statements;
                }
            }

            // Stryker disable once equality : an empty map adds nothing (an alter's own is empty)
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
                // Stryker disable once conditional : a table the project leaves out has no node in the graph, so the test only saves the look-up
                var target = graph.IsTargetNode(child.Key) ? graph.Nodes.GetValueOrDefault(child.Key)?.SemanticNode as TableDefinition : null;
                var column = target is not null && target.InheritsFrom.Contains(table, SqlIdentifiers.NameComparer) ? ColumnOf(target, name) : null;
                if (target is null || column is null)
                {
                    continue;
                }

                // A child's own expression, unchanged, stays, with what is below it; so does a column that another parent has too, which is changed in place.
                if (LiveColumn(child, column) is { IsGenerated: true } shared && ParentsWith(child, shared.Name, graph) > 1)
                {
                    continue;
                }

                if (LiveColumn(child, column) is { IsGenerated: true, InheritedFromTable: null } kept && AlterOperation.SameGeneration(kept, column))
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

    /// <summary>How many of a live table's parents have a column.</summary>
    private static int ParentsWith(TableDefinition live, string column, DependencyGraph graph)
        => live.InheritsFrom.Count(parent => graph.ReplacedTables.TryGetValue(parent, out var above) && ColumnOf(above, column) is not null);

    /// <summary>
    /// The generated columns of <c>INHERITS</c> children whose expression changes while a kept parent has the column too (G-441), by table. PostgreSQL refuses to drop
    /// one, so it is changed with <c>SET EXPRESSION</c> (17 and later), on each table below that changes with it too, or not at all when the parent's changes: the
    /// parent's alter has then dropped it and added it again.
    /// </summary>
    private static Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> FindGeneratedInPlace(IReadOnlyList<ModifiedChange> modifiedChanges, DependencyGraph graph)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>>(SqlIdentifiers.NameComparer);
        var children = LiveChildren(graph);
        foreach (var change in modifiedChanges)
        {
            var oldTable = change.OldNode as TableDefinition;
            var newTable = change.NewNode as TableDefinition;
            // Stryker disable once logical,equality : a table without parents has no kept parent, so none of its columns is found; and a modified change pairs two
            // tables or two nodes of another kind, never one of each
            if (oldTable is not { InheritsFrom.Count: > 0 } || newTable is null)
            {
                continue;
            }

            var parents = KeptParents(oldTable, newTable, graph);
            var columns = new Dictionary<string, IReadOnlyList<string>>(SqlIdentifiers.NameComparer);
            foreach (var column in newTable.Columns)
            {
                var above = Changes(oldTable, column) ? ColumnOf(parents, column.Name) : null;
                if (above is null)
                {
                    continue;
                }

                // With two parents PostgreSQL never drops it here: each parent's goes and comes back while the other still has it, so it keeps its old expression.
                var statements = new List<string>();
                if (ParentsWith(oldTable, LiveColumn(oldTable, column)!.Name, graph) < 2 && parents.Any(parent => graph.ReplacedTables.TryGetValue(parent.Key, out var live) && ColumnOf(parent, column.Name) is { } parentColumn && Changes(live, parentColumn)))
                {
                    // One that ends up as its parent's is the parent's (the alter sees to it).
                    if (AlterOperation.SameGeneration(above, column))
                    {
                        continue;
                    }
                }
                else
                {
                    Set(oldTable, newTable, column, statements);
                }

                columns[column.Name] = statements;
            }

            // Stryker disable once equality : an empty map adds nothing (an alter's own is empty, and a table's missing one is read as empty)
            if (columns.Count > 0)
            {
                result[change.NodeId] = columns;
            }
        }

        return result;

        static bool Changes(TableDefinition live, ColumnDefinition column)
            => column.IsGenerated && LiveColumn(live, column) is { IsGenerated: true } before && !AlterOperation.SameGeneration(before, column);

        void Set(TableDefinition live, TableDefinition target, ColumnDefinition column, List<string> statements)
        {
            statements.Add(AlterOperation.SetExpression(target, column));
            foreach (var child in (children.GetValueOrDefault(live.Key) ?? []).OrderBy(static child => child.Key, StringComparer.Ordinal))
            {
                if (graph.IsTargetNode(child.Key) && graph.Nodes.TryGetValue(child.Key, out var node) && node.SemanticNode is TableDefinition below
                    && below.InheritsFrom.Contains(live.Key, SqlIdentifiers.NameComparer) && ColumnOf(below, column.Name) is { } own && Changes(child, own))
                {
                    Set(child, below, own, statements);
                }
            }
        }
    }

    /// <summary>
    /// For each column that an alter makes NOT NULL, or adds as NOT NULL, the partitions and children already in the database that name the constraint otherwise
    /// (G-438), the furthest down first. A column added to a child that lists it has its constraint from that (<see cref="FindColumnAddsInChildren"/>). A
    /// <c>NOT VALID</c> or <c>NO INHERIT</c> one has a statement of its own.
    /// </summary>
    private static Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<(string Table, string Name)>>> FindNotNullNamesBelow(IReadOnlyList<ModifiedChange> modifiedChanges, DependencyGraph graph)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<string, IReadOnlyList<(string Table, string Name)>>>(SqlIdentifiers.NameComparer);
        var children = LiveChildren(graph);
        foreach (var change in modifiedChanges)
        {
            var oldTable = change.OldNode as TableDefinition;
            var newTable = change.NewNode as TableDefinition;
            // Stryker disable once logical : a modified change pairs two tables or two nodes of another kind, never one of each, so the first || cannot be told from &&;
            // the rest is covered
            if (oldTable is null || newTable is null || !children.ContainsKey(oldTable.Key))
            {
                continue;
            }

            var parents = KeptParents(oldTable, newTable, graph);
            var madeAgain = ColumnsMadeAgain(oldTable, newTable).Values.ToHashSet(SqlIdentifiers.NameComparer);
            var names = new Dictionary<string, IReadOnlyList<(string Table, string Name)>>(SqlIdentifiers.NameComparer);
            foreach (var column in newTable.Columns)
            {
                var live = LiveColumn(oldTable, column);
                if (column.AllowsNull || column.NotNullIsNotValid || column.NotNullNoInherit
                    || ColumnOf(parents, column.Name) is { AllowsNull: false })
                {
                    continue;
                }

                var below = new List<(string Table, string Name)>();
                if (live is { AllowsNull: false } && !madeAgain.Contains(column.Name))
                {
                    // Already NOT NULL: PostgreSQL renames the constraint only when every table below has it under the same name.
                    if (live.NotNullName is { } liveName && column.NotNullName is { } newName && !string.Equals(liveName, newName, StringComparison.Ordinal))
                    {
                        below.AddRange(Descendants(oldTable.Key, children)
                            .Select(table => (Table: table, Column: ColumnOf(table, live.Name)))
                            .Where(pair => pair.Column is { AllowsNull: false, NotNullName: { } own } && !string.Equals(own, liveName, StringComparison.Ordinal))
                            .Select(static pair => (EnumSwapSql.Qualify(pair.Table.SchemaName, pair.Table.Name), pair.Column!.NotNullName!)));
                        if (below.Count > 0)
                        {
                            names[column.Name] = below;
                        }
                    }

                    // Stryker disable once statement : a table below a NOT NULL column has it NOT NULL too, and AddNames names only one that is not, so going on to it
                    // adds nothing
                    continue;
                }

                AddNames(oldTable.Key, column.Name, column.NotNullName ?? $"{newTable.Name}_{column.Name}_not_null", live is null || madeAgain.Contains(column.Name), below);
                if (below.Count > 0)
                {
                    names[column.Name] = below;
                }
            }

            // Stryker disable once equality : an empty map adds nothing (an alter's own is empty)
            if (names.Count > 0)
            {
                result[change.NodeId] = names;
            }
        }

        return result;

        void AddNames(string table, string name, string parentName, bool added, List<(string Table, string Name)> names)
        {
            foreach (var child in (children.GetValueOrDefault(table) ?? []).OrderBy(static child => child.Key, StringComparer.Ordinal))
            {
                // Stryker disable once conditional : a table the project leaves out has no node in the graph, so the test only saves the look-up
                var target = graph.IsTargetNode(child.Key) ? graph.Nodes.GetValueOrDefault(child.Key)?.SemanticNode as TableDefinition : null;
                var column = target is not null && LiveParents(target).Contains(table, SqlIdentifiers.NameComparer) ? ColumnOf(target, name) : null;
                if (target is null || column is null)
                {
                    continue;
                }

                var ownName = column.NotNullName is { Length: > 0 } stated ? stated : parentName;
                AddNames(child.Key, name, ownName, added, names);
                var addedByItself = added && target.PartitionOfTableName is null && column.InheritedFromTable is null;
                if (!string.Equals(ownName, parentName, StringComparison.Ordinal) && !column.NotNullNoInherit && !addedByItself && (added || LiveColumn(child, column) is not { AllowsNull: false }))
                {
                    names.Add((EnumSwapSql.Qualify(target.SchemaName, target.Name), ownName));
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
        var leftBehind = new Dictionary<string, HashSet<string>>(SqlIdentifiers.NameComparer);
        foreach (var change in modifiedChanges)
        {
            var oldTable = change.OldNode as TableDefinition;
            var newTable = change.NewNode as TableDefinition;
            // Stryker disable once logical : a modified change pairs two tables or two nodes of another kind, never one of each, so the first || cannot be told from
            // &&; the rest is covered
            if (oldTable is not { PartitionOfTableName: null } || newTable is null || !children.ContainsKey(oldTable.Key)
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
                if (!again && column.InheritedFromTable is { } from && newTable.InheritsFrom.Contains(from, SqlIdentifiers.NameComparer))
                {
                    // Dropped with the parent's.
                    continue;
                }

                // Stryker disable once linq : the alter reads a drop only for a column it drops (or makes again), so one written for a column that stays is never read
                var stays = newTable.Columns.Any(after => SqlIdentifiers.NameComparer.Equals(after.Name, column.Name) || (after.RenamedFrom is { } before && SqlIdentifiers.NameComparer.Equals(before, column.Name)));
                if (!again &&
                    // Stryker disable once logical : the alter reads a drop only for a column it drops (or makes again); one that stays, or is only made ordinary, is
                    // never read, so writing it changes nothing
                    (stays || !gone.Contains(column.Name)))
                // Stryker disable once block : as above
                {
                    // Stryker disable once statement : as above
                    continue;
                }

                // A renamed column has its new name, on the children too, when it is dropped to be added again.
                var statements = new List<string>();
                if (Drop(oldTable, column.Name, newName ?? column.Name, again, statements))
                {
                    drops[column.Name] = statements;
                }
            }

            // Stryker disable once equality : an empty map adds nothing (an alter's own is empty)
            if (drops.Count > 0)
            {
                result[change.NodeId] = drops;
            }
        }

        // A table whose last parent with the column is altered after this one keeps it as its own; its own alter, which comes after them all, drops it.
        foreach (var (key, columns) in leftBehind)
        {
            var drops = new Dictionary<string, IReadOnlyList<string>>(result.GetValueOrDefault(key) ?? new Dictionary<string, IReadOnlyList<string>>(), SqlIdentifiers.NameComparer);
            foreach (var column in columns)
            {
                var statements = new List<string>();
                Drop(graph.ReplacedTables[key], column, column, again: false, statements);
                drops[column] = statements;
            }

            result[key] = drops;
        }

        return result;

        // Adds the statements that drop the column from the table and from what inherits it; true when that is not one plain DROP COLUMN.
        bool Drop(TableDefinition table, string liveName, string name, bool again, List<string> statements)
        {
            var below = new List<string>();
            var shared = new List<(string Key, bool Leaves)>();
            var only = false;
            foreach (var child in (children.GetValueOrDefault(table.Key) ?? []).OrderBy(static child => child.Key, StringComparer.Ordinal))
            {
                // A removed table is dropped by now.
                var live = removedByNodeId.ContainsKey(child.Key) ? null : ColumnOf(child, liveName);
                if (live is null)
                {
                    continue;
                }

                var others = child.InheritsFrom
                    .Where(other => !SqlIdentifiers.NameComparer.Equals(other, table.Key) && graph.ReplacedTables.TryGetValue(other, out var parent) && ColumnOf(parent, liveName) is not null)
                    .ToArray();
                var target = graph.IsTargetNode(child.Key) && graph.Nodes.TryGetValue(child.Key, out var node) ? node.SemanticNode as TableDefinition : null;
                if (target is not null && !target.InheritsFrom.Contains(table.Key, SqlIdentifiers.NameComparer))
                {
                    // Its own alter, which may come before or after this one, does what the project says.
                    only = true;
                    continue;
                }

                if (again && others.Length > 0)
                {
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

                    // A child that takes the column from this table and that the project gives an expression of its own, other than the parent's new one, keeps
                    // its column as it is (PostgreSQL 16 and later let a child's differ): the parent's goes alone and, added again, merges with it (G-464).
                    if (live.InheritedFromTable is not null && target is not null && ColumnOf(target, name) is { InheritedFromTable: null, IsGenerated: true } own
                        && graph.Nodes.TryGetValue(table.Key, out var parentNode) && parentNode.SemanticNode is TableDefinition parentProject
                        && ColumnOf(parentProject, name) is { } parentAfter
                        && !AlterOperation.SameGeneration(own, parentAfter))
                    {
                        only = true;
                        continue;
                    }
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
                else if (others.Length > 0)
                {
                    // PostgreSQL drops it from the child with the last of its parents' that goes.
                    if (
                        // Stryker disable once logical : a child that keeps the column through another parent never drops it, so the drop its alter would be given is
                        // never read
                        target is not null && ColumnOf(target, liveName) is null)
                    {
                        shared.Add((child.Key, others.Any(other => !target.InheritsFrom.Contains(other, SqlIdentifiers.NameComparer))));
                    }

                    continue;
                }

                only |= Drop(child, liveName, name, again, below);
            }

            statements.Add($"ALTER TABLE {(only ? "ONLY " : string.Empty)}{EnumSwapSql.Qualify(table.SchemaName, table.Name)} DROP COLUMN {EnumSwapSql.Quote(name)};");
            if (only)
            {
                statements.AddRange(below);
            }

            foreach (var (key, _) in shared.Where(child => only || child.Leaves))
            {
                if (!leftBehind.TryGetValue(key, out var columns))
                {
                    leftBehind[key] = columns = new HashSet<string>(SqlIdentifiers.NameComparer);
                }

                columns.Add(liveName);
            }

            return only;
        }
    }
}

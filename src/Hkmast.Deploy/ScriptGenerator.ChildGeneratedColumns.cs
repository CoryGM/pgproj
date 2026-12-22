using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy;

/// <summary>
/// An <c>INHERITS</c> child's own generated columns around a change to the parent's column they use (G-434). PostgreSQL refuses to drop or retype that column while
/// they use it, and the parent is altered before the child.
/// </summary>
public sealed partial class ScriptGenerator
{
    /// <summary>
    /// The statements that drop, or make ordinary, the generated columns of children whose own alter does so anyway, before a table above them drops or retypes a
    /// column. <paramref name="madeWay"/> gets those columns by table, for the child's alter to leave out. One renamed in the same publish and made ordinary
    /// stops being generated here under its old name, and its alter renames it (G-464). One changed in place to use a column the child adds has that column
    /// added here first (<paramref name="addedToMakeWay"/>, which the alter then does not add).
    /// </summary>
    private static List<SqlOperation> MakeWayInChildren(
        IReadOnlyList<ModifiedChange> modifiedChanges,
        DependencyGraph graph,
        IReadOnlyDictionary<string, IReadOnlySet<string>> recollatedColumns,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IReadOnlyList<string>>> generatedInPlace,
        Dictionary<string, IReadOnlySet<string>> madeWay,
        Dictionary<string, IReadOnlySet<string>> addedToMakeWay)
    {
        var result = new List<SqlOperation>();
        // Stryker disable once logical : a modified change pairs two tables or two nodes of another kind, never one of each, so the first && cannot be told from ||; the
        // last one is covered (an index's change cannot be read as a table's)
        var changes = modifiedChanges
            .Where(static change => change.OldNode is TableDefinition && change.NewNode is TableDefinition && !IsDropAndRecreateObject(change))
            .ToDictionary(static change => change.NodeId, SqlIdentifiers.NameComparer);
        foreach (var change in changes.Values.OrderBy(static change => change.NodeId, StringComparer.Ordinal))
        {
            var (oldTable, newTable) = ((TableDefinition)change.OldNode, (TableDefinition)change.NewNode);
            if (oldTable.InheritsFrom.Count == 0 || !Ancestors(oldTable).Any(ancestor => changes.TryGetValue(ancestor, out var above)
                && ColumnsChangedUnderDependents((TableDefinition)above.OldNode, (TableDefinition)above.NewNode, ColumnCollationChanges.Of(recollatedColumns, (TableDefinition)above.NewNode)).Count > 0))
            {
                continue;
            }

            var leaving = ColumnsNoLongerInTheWay(oldTable, newTable);
            var inPlace = generatedInPlace.GetValueOrDefault(change.NodeId);
            var columns = oldTable.Columns
                .Where(column => column.IsGenerated && leaving.Contains(column.Name)
                    // One the parent has too is changed in place, or dropped with the parent's (G-441).
                    && (inPlace?.GetValueOrDefault(column.Name) is { Count: > 0 }
                        || (column.InheritedFromTable is null && !oldTable.InheritsFrom.Any(parent => graph.ReplacedTables.TryGetValue(parent, out var above) && ColumnOf(above, column.Name) is not null)))
                    // One renamed and still generated is renamed by its alter first.
                    && RenamedTo(newTable, column.Name) is not { IsGenerated: true })
                .ToArray();
            // Stryker disable once statement,block : without the continue the table gets an empty set of columns made way for, which is what its alter has when it gets none
            if (columns.Length == 0)
            {
                continue;
            }

            madeWay[change.NodeId] = columns.Select(static column => column.Name).ToHashSet(SqlIdentifiers.NameComparer);
            var added = new HashSet<string>(SqlIdentifiers.NameComparer);
            foreach (var column in columns)
            {
                var after = RenamedTo(newTable, column.Name) ?? newTable.Columns.FirstOrDefault(after => SqlIdentifiers.NameComparer.Equals(after.Name, column.Name));
                IReadOnlyList<string> statements;
                if (inPlace?.GetValueOrDefault(column.Name) is { Count: > 0 } changed)
                {
                    // The columns its new expression uses that the child adds are added first, as SET EXPRESSION needs them (G-464).
                    var adds = newTable.Columns
                        .Where(candidate => ColumnOf(oldTable, candidate.Name) is null && candidate.RenamedFrom is null && candidate.InheritedFromTable is null
                            && after is not null && AlterOperation.UsesAddedColumn(oldTable, newTable, after) && after.GeneratedExpression!.Contains(candidate.Name, StringComparison.OrdinalIgnoreCase)
                            && added.Add(candidate.Name))
                        .Select(candidate => $"ALTER TABLE {EnumSwapSql.Qualify(newTable.SchemaName, newTable.Name)} ADD COLUMN {CreateOperation.BuildColumnDefinitionSql(candidate)};");
                    statements = [.. adds, .. changed];
                }
                else
                {
                    statements = AlterOperation.MakeGeneratedColumnWay(newTable, column, after);
                }

                result.AddRange(statements.Select((statement, i) => new PreservedStatementOperation
                {
                    NodeId = change.NodeId,
                    NodeKind = change.NodeKind,
                    Statement = statement,
                    Reason = i == 0 ? $"{DatabaseModel.ShownKey(change.NodeId)}.{column.Name} makes way for a change to a table it inherits from: PostgreSQL refuses to change a column a generated column uses." : null,
                }));
            }

            if (added.Count > 0)
            {
                addedToMakeWay[change.NodeId] = added;
            }
        }

        return result;

        static ColumnDefinition? RenamedTo(TableDefinition table, string before)
            => table.Columns.FirstOrDefault(column => column.RenamedFrom is { } from && SqlIdentifiers.NameComparer.Equals(from, before));

        IEnumerable<string> Ancestors(TableDefinition table)
        {
            var seen = new HashSet<string>(SqlIdentifiers.NameComparer);
            var pending = new Queue<string>(table.InheritsFrom);
            while (pending.TryDequeue(out var key))
            {
                if (seen.Add(key))
                {
                    yield return key;
                    foreach (var parent in graph.ReplacedTables.GetValueOrDefault(key)?.InheritsFrom ?? [])
                    {
                        pending.Enqueue(parent);
                    }
                }
            }
        }
    }
}

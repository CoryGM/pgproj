using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy;

/// <summary>
/// A column default that calls a function which reads the default's own table (G-484). PostgreSQL has both only in one order: the table without the default, the
/// function, and then the default.
/// </summary>
public sealed partial class ScriptGenerator
{
    private static List<SqlOperation> DeferDefaults(List<SqlOperation> operations, DependencyGraph graph)
    {
        if (graph.SplitDefaults.Count == 0)
        {
            return operations;
        }

        var result = new List<SqlOperation>(operations);
        foreach (var (tableId, splits) in graph.SplitDefaults.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            TakeDefaultsOffBeforeDrops(result, tableId, splits);

            foreach (var split in splits.GroupBy(static split => split.Column, SqlIdentifiers.NameComparer))
            {
                var index = result.FindIndex(operation => SqlIdentifiers.NameComparer.Equals(operation.NodeId, tableId) && WrittenTable(operation) is not null);
                if (index < 0)
                {
                    break;
                }

                // A function replaced in place exists already, so the default can be written with the table.
                var functions = split.Select(static call => call.FunctionId).ToHashSet(SqlIdentifiers.NameComparer);
                var last = result.FindLastIndex(operation => operation is CreateOperation { IsReplacedInPlace: false, Node: FunctionDefinition } && functions.Contains(operation.NodeId));
                var table = WrittenTable(result[index])!;
                var column = table.Columns.First(column => SqlIdentifiers.NameComparer.Equals(column.Name, split.Key));
                if (last < index || !IsDefaultWritten(result[index], column))
                {
                    continue;
                }

                result[index] = WithoutDefault(result[index], column.Name);

                var shown = DatabaseModel.ShownKey(tableId);
                var after = new List<SqlOperation>
                {
                    DefaultStatement(table, column, column.OverridesInheritedDefault, $"the default of {shown}.{column.Name} is set here, since it calls a function that reads {shown}."),
                };

                // The statement reaches the tables below this one, and those already written may have a default of their own (as in RestoreChildDefaults).
                if (!column.OverridesInheritedDefault)
                {
                    foreach (var child in ProjectDescendants(tableId, graph))
                    {
                        var written = result.FindIndex(operation => SqlIdentifiers.NameComparer.Equals(operation.NodeId, child.Key) && WrittenTable(operation) is not null);
                        if (written >= 0 && written < last
                            && child.Columns.FirstOrDefault(own => SqlIdentifiers.NameComparer.Equals(own.Name, column.Name)) is { } own
                            && HasPlainDefault(own) && !SameDefault(column, own))
                        {
                            after.Add(DefaultStatement(child, own, only: true, $"{DatabaseModel.ShownKey(child.Key)} keeps its own default for {own.Name}: PostgreSQL gave it the one of {shown} above."));
                        }
                    }
                }

                result.InsertRange(last + 1, after);
            }
        }

        return result;
    }

    /// <summary>When the table and the function are both dropped, neither can go first: the default is taken off before the function's drop.</summary>
    private static void TakeDefaultsOffBeforeDrops(List<SqlOperation> operations, string tableId, IReadOnlyList<SplitDefault> splits)
    {
        var tableDrop = operations.FindIndex(operation => operation is DropOperation { Node: TableDefinition } && SqlIdentifiers.NameComparer.Equals(operation.NodeId, tableId));
        if (tableDrop < 0)
        {
            return;
        }

        var table = (TableDefinition)((DropOperation)operations[tableDrop]).Node;
        foreach (var split in splits.GroupBy(static split => split.Column, SqlIdentifiers.NameComparer))
        {
            var functions = split.Select(static call => call.FunctionId).ToHashSet(SqlIdentifiers.NameComparer);
            var functionDrop = operations.FindIndex(operation => operation is DropOperation && functions.Contains(operation.NodeId));
            if (functionDrop >= 0 && functionDrop < operations.FindIndex(operation => operation is DropOperation { Node: TableDefinition } && SqlIdentifiers.NameComparer.Equals(operation.NodeId, tableId)))
            {
                var shown = DatabaseModel.ShownKey(tableId);
                operations.Insert(functionDrop, new PreservedStatementOperation
                {
                    NodeId = tableId,
                    NodeKind = ChangeNodeKind.Table,
                    Statement = $"ALTER TABLE {EnumSwapSql.Qualify(table.SchemaName, table.Name)} ALTER COLUMN {EnumSwapSql.Quote(split.Key)} DROP DEFAULT",
                    Reason = $"the default of {shown}.{split.Key} calls a function that reads {shown}, so it is taken off before both are dropped.",
                });
            }
        }
    }

    private static TableDefinition? WrittenTable(SqlOperation operation)
        => operation switch
        {
            CreateOperation { Node: TableDefinition created } => created,
            AlterOperation { Change.NewNode: TableDefinition altered } => altered,
            _ => null,
        };

    /// <summary>Whether the operation writes the column's default: a new table or column, a changed default, or one in place of an identity.</summary>
    private static bool IsDefaultWritten(SqlOperation operation, ColumnDefinition column)
        => operation is not AlterOperation { Change.OldNode: TableDefinition live }
            || LiveColumn(live, column) is not { } old
            || !HasPlainDefault(old)
            || WritesDefault(old, column);

    private static SqlOperation WithoutDefault(SqlOperation operation, string columnName)
        => operation switch
        {
            CreateOperation { Node: TableDefinition created } create => create with { Node = WithoutDefault(created, columnName) },
            AlterOperation { Change.NewNode: TableDefinition altered } alter => alter with { Change = alter.Change with { NewNode = WithoutDefault(altered, columnName) } },
            _ => operation,
        };

    private static TableDefinition WithoutDefault(TableDefinition table, string columnName)
        => table with
        {
            Columns = [.. table.Columns.Select(column => SqlIdentifiers.NameComparer.Equals(column.Name, columnName)
                ? column with { RawDefaultExpression = null, DefaultExpressionNode = null, NormalizedDefaultExpression = null, ServerRenderedDefault = null }
                : column)],
            InheritedColumnDefaults = [.. table.InheritedColumnDefaults.Where(listed => !SqlIdentifiers.NameComparer.Equals(listed.ColumnName, columnName))],
        };

    private static PreservedStatementOperation DefaultStatement(TableDefinition table, ColumnDefinition column, bool only, string reason)
        => new()
        {
            NodeId = table.Key,
            NodeKind = ChangeNodeKind.Table,
            Statement = $"ALTER TABLE {(only ? "ONLY " : string.Empty)}{EnumSwapSql.Qualify(table.SchemaName, table.Name)} ALTER COLUMN {EnumSwapSql.Quote(column.Name)} "
                + (string.IsNullOrWhiteSpace(column.RawDefaultExpression) ? "DROP DEFAULT" : $"SET DEFAULT {column.RawDefaultExpression}"),
            Reason = reason,
        };

    private static IEnumerable<TableDefinition> ProjectDescendants(string tableId, DependencyGraph graph)
    {
        var children = new Dictionary<string, List<TableDefinition>>(SqlIdentifiers.NameComparer);
        foreach (var table in graph.Nodes.Values.Where(node => graph.IsTargetNode(node.NodeId)).Select(static node => node.SemanticNode).OfType<TableDefinition>())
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

        return Descendants(tableId, children).OrderBy(static table => table.Key, StringComparer.Ordinal);
    }
}

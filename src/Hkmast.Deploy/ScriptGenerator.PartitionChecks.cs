using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy;

public sealed partial class ScriptGenerator
{
    /// <summary>
    /// A partition created with its own columns and attached (<see cref="TableDefinition.PartitionKeepsOwnColumns"/>) must have every CHECK its parent has by then, or PostgreSQL
    /// refuses the attach (<c>child table is missing constraint "k"</c>; G-495). So its <c>CREATE TABLE</c> is given those the parent, and the parent's own parents, have at that
    /// point of the script: the ones the database has that no operation before it drops, and the ones created before it. One added after it reaches the partition from the parent.
    /// </summary>
    private static List<SqlOperation> AddParentChecks(List<SqlOperation> operations, DependencyGraph graph)
    {
        if (!operations.Any(static operation => operation is CreateOperation { Node: TableDefinition { PartitionKeepsOwnColumns: true } }))
        {
            return operations;
        }

        // What the script starts with: a CHECK its first operation drops or alters is there as it was, one it creates is not, and one it leaves alone is as the project has it.
        // One a table's LIKE makes has no operation either; it is there once its table is, which is before any partition of the table.
        var touched = new HashSet<string>(SqlIdentifiers.NameComparer);
        var checks = new Dictionary<string, ConstraintDefinition>(SqlIdentifiers.NameComparer);
        foreach (var operation in operations)
        {
            if (operation.NodeKind == ChangeNodeKind.Constraint && operation is CreateOperation or DropOperation or AlterOperation && touched.Add(operation.NodeId)
                && operation is DropOperation { Node: ConstraintDefinition } or AlterOperation { Change.OldNode: ConstraintDefinition })
            {
                checks[operation.NodeId] = operation is DropOperation drop ? (ConstraintDefinition)drop.Node : (ConstraintDefinition)((AlterOperation)operation).Change.OldNode;
            }
        }

        foreach (var (key, node) in graph.Nodes)
        {
            if (node.SemanticNode is ConstraintDefinition constraint && graph.IsTargetNode(key) && !touched.Contains(key))
            {
                checks[key] = constraint;
            }
        }

        for (var index = 0; index < operations.Count; index++)
        {
            switch (operations[index])
            {
                case DropOperation { Node: ConstraintDefinition } drop:
                    checks.Remove(drop.NodeId);
                    break;
                case CreateOperation { Node: ConstraintDefinition created }:
                    checks[operations[index].NodeId] = created;
                    break;
                case AlterOperation { Change.NewNode: ConstraintDefinition altered }:
                    checks[operations[index].NodeId] = altered;
                    break;
                case CreateOperation { Node: TableDefinition { PartitionKeepsOwnColumns: true } table } create:
                    operations[index] = create with { ParentChecks = ParentChecksOf(table, checks.Values, graph) };
                    break;
            }
        }

        return operations;
    }

    /// <summary>The CHECKs of <paramref name="checks"/> on the tables <paramref name="table"/> is a partition of, at any depth, each name once.</summary>
    private static List<ConstraintDefinition> ParentChecksOf(TableDefinition table, IReadOnlyCollection<ConstraintDefinition> checks, DependencyGraph graph)
    {
        var result = new List<ConstraintDefinition>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(SqlIdentifiers.NameComparer) { table.Key };
        for (var child = table; !string.IsNullOrWhiteSpace(child.PartitionOfTableName);)
        {
            var parentKey = DatabaseModel.CreateKey(child.PartitionOfSchemaName, child.PartitionOfTableName);
            if (!seen.Add(parentKey) || !graph.Nodes.TryGetValue(parentKey, out var node) || node.SemanticNode is not TableDefinition parent)
            {
                break;
            }

            result.AddRange(checks
                .Where(check => string.Equals(check.ConstraintType?.Trim(), "CHECK", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(check.RawCheckExpression)
                    && check.TableName is not null
                    && SqlIdentifiers.NameComparer.Equals(DatabaseModel.CreateKey(check.SchemaName, check.TableName), parentKey))
                .OrderBy(static check => check.Name, StringComparer.Ordinal)
                .Where(check => names.Add(check.Name)));
            child = parent;
        }

        return result;
    }
}

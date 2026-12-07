using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Semantics;

namespace PgProj.Deploy;

/// <summary>
/// What PostgreSQL drops with a column that a table's alter drops and adds again (G-439): its indexes, the constraints and extended statistics that use it, and the
/// privileges granted on it. A generated column whose expression changes is made again this way (G-71), and so is a virtual one that becomes ordinary (G-433).
/// </summary>
public sealed partial class ScriptGenerator
{
    /// <summary>
    /// Makes each index, constraint, and statistics object that the project keeps on such a column a rebuild of its own: dropped before the table's alter and created
    /// again after it, with its comment and flags. A foreign key on one of those keys follows through <see cref="AddReferencingForeignKeyRebuilds"/>.
    /// </summary>
    private static void AddDependentsOfColumnsMadeAgain(
        DependencyGraph graph,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> columnsMadeAgain,
        Dictionary<string, ModifiedChange> modifiedByNodeId,
        IReadOnlyDictionary<string, AddedChange> addedByNodeId,
        IReadOnlyDictionary<string, RemovedChange> removedByNodeId,
        HashSet<string> forcedRebuilds,
        Dictionary<string, string> reasons)
    {
        if (columnsMadeAgain.Count == 0)
        {
            return;
        }

        foreach (var node in graph.Nodes.Values.OrderBy(static node => node.NodeId, StringComparer.OrdinalIgnoreCase))
        {
            if (!graph.IsTargetNode(node.NodeId) || addedByNodeId.ContainsKey(node.NodeId) || removedByNodeId.ContainsKey(node.NodeId))
            {
                continue;
            }

            (string? Table, IEnumerable<string> Columns) used = node.SemanticNode switch
            {
                ConstraintDefinition constraint => (TableKey(constraint.SchemaName, constraint.TableName), IsForeignKey(constraint)
                    ? constraint.ForeignKeyColumns
                    : constraint.ReferencedColumns.Concat(constraint.PrimaryKeyColumns).Concat(constraint.UniqueColumns).Concat(constraint.IncludeColumns)),
                IndexDefinition index => (TableKey(index.SchemaName, index.TableName), index.ReferencedColumns.Concat(index.KeyColumns).Concat(index.IncludeColumns)),
                StatisticsDefinition statistics => (TableKey(statistics.TableSchemaName ?? statistics.SchemaName, statistics.TableName), StatisticsColumns(statistics)),
                _ => (null, []),
            };
            if (used.Table is null || !columnsMadeAgain.TryGetValue(used.Table, out var columns))
            {
                continue;
            }

            var names = columns.Values.ToHashSet(PgProj.Parser.SqlIdentifiers.NameComparer);
            var column = used.Columns
                .Select(reference => names.Contains(reference) || !PgProj.Parser.SqlIdentifiers.TrySplitLastKeyPart(reference, out _, out var name) ? reference : name)
                .FirstOrDefault(names.Contains);
            if (column is null || !forcedRebuilds.Add(node.NodeId))
            {
                continue;
            }

            reasons[node.NodeId] = $"it uses column {used.Table}.{column}, which is dropped and added again, and PostgreSQL drops it with the column";
            if (!modifiedByNodeId.ContainsKey(node.NodeId))
            {
                modifiedByNodeId[node.NodeId] = new ModifiedChange
                {
                    NodeId = node.NodeId,
                    NodeKind = ChangeRecord.MapKind(node.SemanticNode),
                    OldNode = node.SemanticNode,
                    NewNode = node.SemanticNode,
                    Details = [],
                };
            }
        }
    }

    /// <summary>
    /// The privileges granted on such a column itself, given again: the project's grants that list it (one already there for the other columns is repeated, which
    /// changes nothing), and what the database had when the project leaves grants out (G-87).
    /// </summary>
    private static IEnumerable<SqlOperation> RegrantColumnsMadeAgain(
        DependencyGraph graph,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> columnsMadeAgain,
        IReadOnlyDictionary<string, AddedChange> addedByNodeId)
    {
        foreach (var (table, columns) in columnsMadeAgain)
        {
            var names = columns.Values.ToHashSet(PgProj.Parser.SqlIdentifiers.NameComparer);
            foreach (var grant in graph.GetDependents(table).Select(static node => node.SemanticNode).OfType<GrantDefinition>())
            {
                if (graph.IsTargetNode(grant.Key) && !addedByNodeId.ContainsKey(grant.Key) && grant.Columns.Any(names.Contains))
                {
                    yield return new CreateOperation
                    {
                        NodeId = grant.Key,
                        NodeKind = ChangeNodeKind.Grant,
                        Node = grant,
                        IsRestored = true,
                    };
                }
            }

            if (!graph.Nodes.TryGetValue(table, out var tableNode))
            {
                continue;
            }

            foreach (var privilege in UnmodeledPrivilegesOn(tableNode.SemanticNode, graph.ReplacedUnmodeledPrivileges))
            {
                foreach (var column in privilege.Columns.Where(columns.ContainsKey))
                {
                    yield return new PreservedStatementOperation
                    {
                        NodeId = table,
                        NodeKind = ChangeNodeKind.Grant,
                        Statement = $"GRANT {privilege.ColumnPrivilege} ({Quote(columns[column])}) {privilege.ColumnGrantTail}",
                        Reason = $"Column {table}.{columns[column]} was dropped and added again above; this privilege on it is restored (grants are not modeled).",
                    };
                }
            }
        }
    }

    /// <summary>
    /// The columns a statistics object names. An expression's are not resolved, so each word in it counts: at worst one that does not use the column is made again,
    /// which loses nothing the next <c>ANALYZE</c> does not collect.
    /// </summary>
    private static IEnumerable<string> StatisticsColumns(StatisticsDefinition statistics)
        => statistics.Elements.SelectMany(static element => element.RawExpression is { } expression
            ? expression.Split('"').SelectMany(static (part, i) => i % 2 == 1 ? [part] : System.Text.RegularExpressions.Regex.Split(part.ToLowerInvariant(), @"[^\w$]+"))
            : element.Name is { } name ? [name] : Enumerable.Empty<string>());

    private static string? TableKey(string? schema, string? table)
        => string.IsNullOrEmpty(table) ? null : schema is null ? PgProj.Parser.SqlIdentifiers.KeyPart(table) : DatabaseModel.CreateKey(schema, table);
}

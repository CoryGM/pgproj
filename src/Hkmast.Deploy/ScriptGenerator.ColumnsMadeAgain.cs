using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Semantics;

namespace Hkmast.Deploy;

/// <summary>
/// What PostgreSQL drops with a column that a table's alter drops and adds again (G-439): its indexes, the constraints and extended statistics that use it, and the
/// privileges granted on it. A generated column whose expression changes is made again this way (G-71), and so is a virtual one that becomes ordinary (G-433).
/// A column whose type changes keeps them, but PostgreSQL carries an expression over with casts to the old type (G-442), so those with an expression are rebuilt too.
/// </summary>
public sealed partial class ScriptGenerator
{
    /// <summary>
    /// Makes each index, constraint, and statistics object that the project keeps on such a column a rebuild of its own: dropped before the table's alter and created
    /// again after it, with its comment and flags. On a column that only changes type (<paramref name="retypedColumns"/>), one with an expression: a <c>CHECK</c>, an
    /// index or exclusion constraint with a predicate or an expression key, a statistics object on an expression. A foreign key on one of those keys follows through
    /// <see cref="AddReferencingForeignKeyRebuilds"/>. True when an edge was added, so the order must be computed again.
    /// </summary>
    private static bool AddDependentsOfColumnsMadeAgain(
        DependencyGraph graph,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> columnsMadeAgain,
        IReadOnlyDictionary<string, IReadOnlySet<string>> retypedColumns,
        Dictionary<string, ModifiedChange> modifiedByNodeId,
        IReadOnlyDictionary<string, AddedChange> addedByNodeId,
        IReadOnlyDictionary<string, RemovedChange> removedByNodeId,
        HashSet<string> forcedRebuilds,
        Dictionary<string, string> reasons)
    {
        if (columnsMadeAgain.Count == 0 && retypedColumns.Count == 0)
        {
            // Stryker disable once boolean : true only has the graph sorted again, which, with no edge added, gives the same order
            return false;
        }

        var checks = new List<ConstraintDefinition>();

        foreach (var node in
            // Stryker disable once linq : each node is handled on its own; the order only changes the order entries are added to maps the operations are sorted from
            // later
            graph.Nodes.Values.OrderBy(static node => node.NodeId, StringComparer.OrdinalIgnoreCase))
        {
            if (!graph.IsTargetNode(node.NodeId) || addedByNodeId.ContainsKey(node.NodeId) || removedByNodeId.ContainsKey(node.NodeId))
            {
                continue;
            }

            (string? Table, IEnumerable<string> Columns) used = node.SemanticNode switch
            {
                ConstraintDefinition constraint => (TableKey(constraint.SchemaName, constraint.TableName), IsForeignKey(constraint)
                    ? constraint.ForeignKeyColumns
                    : constraint.ReferencedColumns.Concat(constraint.PrimaryKeyColumns).Concat(constraint.UniqueColumns).Concat(constraint.IncludeColumns).Concat(ExclusionColumns(constraint))),
                // Stryker disable once linq : the referenced columns hold every column the index uses, qualified, and the key columns the same unqualified, so taking those
                // out of them removes nothing; the other forms are covered
                IndexDefinition index => (TableKey(index.SchemaName, index.TableName), index.ReferencedColumns.Concat(index.KeyColumns).Concat(index.IncludeColumns)),
                // Stryker disable once nullcoalescing : the statistics object's table schema is always filled in (the default schema is given where the SQL names none)
                StatisticsDefinition statistics => (TableKey(statistics.TableSchemaName ?? statistics.SchemaName, statistics.TableName), StatisticsColumns(statistics)),
                _ => (null, []),
            };
            if (used.Table is null)
            {
                continue;
            }

            string? Used(IEnumerable<string> among)
            {
                var names = among.ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);
                return used.Columns
                    .Select(reference => names.Contains(reference) || !Hkmast.Parser.SqlIdentifiers.TrySplitLastKeyPart(reference, out _, out var name) ? reference : name)
                    .FirstOrDefault(names.Contains);
            }

            var madeAgain = columnsMadeAgain.TryGetValue(used.Table, out var columns) ? Used(columns.Values) : null;
            var retyped = madeAgain is null && HasExpression(node.SemanticNode) && retypedColumns.TryGetValue(used.Table, out var types) ? Used(types) : null;
            // Stryker disable once nullcoalescing : retyped is looked for only when madeAgain is null, so at most one of them is not null
            if ((madeAgain ?? retyped) is null)
            {
                continue;
            }

            if (node.SemanticNode is ConstraintDefinition { IsNoInherit: false } checkOnIt && IsCheck(checkOnIt))
            // Stryker disable once block : as below
            {
                // Stryker disable once statement : dead code: DependencyAnalyzer.AddInheritedMergeDependencies (G-234) already makes a parent's constraint depend on its descendants' constraints of the
                // same name, so Reaches finds that path and no edge is ever added here (G-459 found that removing it changes no script)
                checks.Add(checkOnIt);
            }

            if (!forcedRebuilds.Add(node.NodeId))
            {
                continue;
            }

            reasons[node.NodeId] = madeAgain is not null
                ? $"it uses column {used.Table}.{madeAgain}, which is dropped and added again, and PostgreSQL drops it with the column"
                : $"it uses column {used.Table}.{retyped}, whose type changes, and PostgreSQL would keep its expression with casts to the old type";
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

        // A child (INHERITS) that states its parent's CHECK too has the two merged: PostgreSQL refuses to drop the child's while the parent has its own, and merges
        // them again when the parent's is added after. So the parent's counts as depending on the child's.
        // Stryker disable once boolean : true only has the graph sorted again, which, with no edge added, gives the same order
        var edgeAdded = false;
        // Stryker disable once all : dead code: DependencyAnalyzer.AddInheritedMergeDependencies (G-234) already makes a parent's constraint depend on its descendants' constraints of the
        // same name, so Reaches finds that path and no edge is ever added here (G-459 found that removing it changes no script)
        foreach (var child in checks)
        {
            foreach (var parent in checks.Where(parent => Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(parent.Name, child.Name) && !ReferenceEquals(parent, child)
                && InheritsFrom(graph, TableKey(child.SchemaName, child.TableName)!, TableKey(parent.SchemaName, parent.TableName)!)))
            {
                if (!Reaches(graph, child.Key, parent.Key))
                {
                    graph.AddEdge(parent.Key, child.Key);
                    edgeAdded = true;
                }
            }
        }

        return edgeAdded;
    }

    private static bool IsCheck(ConstraintDefinition constraint) => string.Equals(constraint.ConstraintType?.Trim(), "CHECK", StringComparison.OrdinalIgnoreCase);

    private static bool HasExpression(ISemanticNode node) => node switch
    {
        ConstraintDefinition constraint => IsCheck(constraint) || constraint.RawExclusionPredicateExpression is not null
            || constraint.ExclusionElements.Any(static element => element.RawExpression is not null),
        IndexDefinition index => index.RawPredicateExpression is not null || index.KeyElements.Any(static key => key.RawExpression is not null),
        StatisticsDefinition statistics => statistics.Elements.Any(static element => element.RawExpression is not null),
        // Stryker disable once boolean : a node of another kind has no table, so it is left out before this is asked
        _ => false,
    };

    /// <summary>Whether the project's table <paramref name="child"/> inherits from <paramref name="ancestor"/>, through any number of tables.</summary>
    // Stryker disable once all : used only by the loop above, which is dead code: DependencyAnalyzer.AddInheritedMergeDependencies (G-234) already makes a parent's constraint depend on its descendants' constraints of the
    // same name, so Reaches finds that path and no edge is ever added here (G-459 found that removing it changes no script)
    private static bool InheritsFrom(DependencyGraph graph, string child, string ancestor)
    {
        var seen = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var pending = new Queue<string>([child]);
        while (pending.TryDequeue(out var key))
        {
            if (graph.Nodes.TryGetValue(key, out var node) && node.SemanticNode is TableDefinition table)
            {
                foreach (var parent in table.InheritsFrom.Where(seen.Add))
                {
                    if (Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(parent, ancestor))
                    {
                        return true;
                    }

                    pending.Enqueue(parent);
                }
            }
        }

        return false;
    }

    /// <summary>The project's names of the columns whose type itself changes; a change of length or precision alone leaves an expression as it was.</summary>
    private static IReadOnlySet<string> RetypedColumns(TableDefinition oldTable, TableDefinition newTable)
        => newTable.IsTypedTable
            ? ColumnCollationChanges.Empty
            : newTable.Columns
                .Where(column => LiveColumn(oldTable, column) is { } live && !string.Equals(BaseType(live), BaseType(column), StringComparison.Ordinal))
                .Select(static column => column.Name)
                .ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);

    private static string BaseType(ColumnDefinition column) => (column with { TypeModifiers = [], IntervalFields = null }).GetComparableTypeSignature();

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
            var names = columns.Values.ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);
            foreach (var grant in graph.GetDependents(table).Select(static node => node.SemanticNode).OfType<GrantDefinition>())
            {
                if (graph.IsTargetNode(grant.Key) && !addedByNodeId.ContainsKey(grant.Key) && grant.Columns.Any(names.Contains))
                {
                    yield return new CreateOperation
                    {
                        NodeId = grant.Key,
                        NodeKind = ChangeNodeKind.Grant,
                        Node = grant,
                        // Stryker disable once boolean : a restored grant is told apart only where it revokes a default privilege, and one on columns never does
                        IsRestored = true,
                    };
                }
            }

            // Stryker disable once statement,block : a table whose columns are made again is the project's, so it is in the graph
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

    /// <summary>An exclusion constraint's columns, with those of its predicate and expressions, which are not resolved: each word in them counts.</summary>
    private static IEnumerable<string> ExclusionColumns(ConstraintDefinition constraint)
        => constraint.ExclusionElements.SelectMany(static element => element.RawExpression is { } expression ? Words(expression) : element.Name is { } name ? [name] : [])
            .Concat(constraint.RawExclusionPredicateExpression is { } predicate ? Words(predicate) : []);

    private static IEnumerable<string> Words(string expression)
        => expression.Split('"').SelectMany(static (part, i) => i % 2 == 1 ? [part] : System.Text.RegularExpressions.Regex.Split(part.ToLowerInvariant(), @"[^\w$]+"));

    /// <summary>
    /// The columns a statistics object names. An expression's are not resolved, so each word in it counts: at worst one that does not use the column is made again,
    /// which loses nothing the next <c>ANALYZE</c> does not collect.
    /// </summary>
    private static IEnumerable<string> StatisticsColumns(StatisticsDefinition statistics)
        => statistics.Elements.SelectMany(static element => element.RawExpression is { } expression ? Words(expression) : element.Name is { } name ? [name] : []);

    private static string? TableKey(string? schema, string? table)
        // Stryker disable once conditional : every constraint, index and statistics object names its table, and its schema (the default schema is given where the
        // SQL names none)
        => string.IsNullOrEmpty(table) ? null : schema is null ? Hkmast.Parser.SqlIdentifiers.KeyPart(table) : DatabaseModel.CreateKey(schema, table);
}

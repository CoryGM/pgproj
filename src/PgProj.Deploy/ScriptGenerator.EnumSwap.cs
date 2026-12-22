using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Semantics;

namespace PgProj.Deploy;

public sealed partial class ScriptGenerator
{
    /// <summary>
    /// A type rebuilt under the columns that use it: an enum that loses or reorders a label (G-191), or a composite type that retypes a field (G-119). The
    /// change, the columns moved, by table, and for an enum the labels lost.
    /// </summary>
    private sealed record TypeSwap(ModifiedChange Change, IReadOnlyList<EnumSwapColumn> Columns, IReadOnlyDictionary<string, IReadOnlySet<string>> ColumnsByTable, IReadOnlyList<string> RemovedLabels)
    {
        public TypeDefinition NewType => (TypeDefinition)Change.NewNode;

        public TypeDefinition OldType => (TypeDefinition)Change.OldNode;

        public bool IsEnum => NewType.IsEnum;

        /// <summary>For a composite type, how each value is rebuilt by field name, nested composite fields too (G-395).</summary>
        public CompositeRow? Row { get; init; }
    }

    /// <summary>
    /// The enum types that lose or reorder a label while columns use them and can be rebuilt under them (G-191, the user's decisions of 2026-11-09): every
    /// user is a column of a table the database has and the project keeps, the column is not a partition key, and the table neither inherits nor is a
    /// partition (an inherited column moves with its parent). A domain over the type, a composite field of it, or a routine that uses it is not rebuilt
    /// (decision 4); such a type stays refused, with the reason in <paramref name="refusals"/>. A column the project moves off the type is moved straight to its
    /// new type (G-389), as <paramref name="textCasts"/> says, rather than into the rebuilt type first, which may lack a label it holds.
    /// </summary>
    private static Dictionary<string, TypeSwap> FindEnumSwaps(
        IReadOnlyDictionary<string, IReadOnlyList<string>> inUse,
        IEnumerable<ModifiedChange> modifiedChanges,
        DependencyGraph graph,
        Dictionary<string, string> refusals,
        ColumnTextCasts textCasts)
    {
        var swaps = new Dictionary<string, TypeSwap>(PgProj.Parser.SqlIdentifiers.NameComparer);
        foreach (var change in modifiedChanges)
        {
            var oldType = change.OldNode as TypeDefinition;
            var newType = change.NewNode as TypeDefinition;
            if (!inUse.ContainsKey(change.NodeId) || oldType is not { IsEnum: true } || newType is not { IsEnum: true })
            {
                continue;
            }

            if (OtherTypeUsers(change.NodeId, graph) is { } others)
            {
                refusals[change.NodeId] = $"{others}, and pgproj rebuilds an enum type only under table columns, not under a domain, a composite type, or a routine";
                continue;
            }

            if (!TryCollectSwapColumns(change.NodeId, graph, textCasts, out var columns, out var byTable, out var problem))
            {
                refusals[change.NodeId] = problem;
                continue;
            }

            swaps[change.NodeId] = new TypeSwap(change, columns, byTable, EnumLabelAdditions.Removed(oldType.EnumLabels, newType.EnumLabels, newType.EnumLabelRenames));
        }

        return swaps;
    }

    /// <summary>
    /// The domains, composite types, and routines of the project that use the type, as a clause (<c>app.d uses it</c>), or null when there are none: a
    /// swap does not rebuild them, so a type they use stays refused.
    /// </summary>
    private static string? OtherTypeUsers(string nodeId, DependencyGraph graph)
    {
        var others = graph.GetDependents(nodeId)
            .Where(static node => node.SemanticNode is TypeDefinition or FunctionDefinition or ProcedureDefinition or AggregateDefinition)
            .Select(static node => node.NodeId)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return others.Length == 0
            ? null
            : $"{string.Join(", ", others.Take(5))}{(others.Length > 5 ? $" and {others.Length - 5} more" : string.Empty)} use{(others.Length == 1 ? "s" : string.Empty)} it";
    }

    /// <summary>
    /// The columns of the database's tables that use the type and that a swap moves (G-191, G-119): those of a table the project keeps (one it drops is
    /// dropped before the type is renamed) whose own type is the type, or an array of it (<see cref="ColumnTextCasts.IsOfType"/>). A column of another type
    /// whose default names the type is not moved, but its default is dropped and set again around the swap (G-392), and counts toward neither the
    /// columns by table nor a partition key's refusal. False, with the reason, when a partition or an inheritance child uses it, or a partition key does.
    /// A column the project gives another type is moved straight to it (G-389; for a composite type's rebuild too since G-395, a move to another composite type
    /// rebuilt by field name from the old type), and one whose move pgproj cannot make refuses the rebuild. A column the publish drops (the project has none of
    /// its name, nor one renamed from it) is dropped by the swap, before the old type, and not moved (G-393).
    /// </summary>
    private static bool TryCollectSwapColumns(
        string nodeId,
        DependencyGraph graph,
        ColumnTextCasts types,
        out List<EnumSwapColumn> columns,
        out Dictionary<string, IReadOnlySet<string>> byTable,
        out string problem)
    {
        columns = [];
        byTable = new Dictionary<string, IReadOnlySet<string>>(PgProj.Parser.SqlIdentifiers.NameComparer);
        // Stryker disable once string : the problem is read only when the method returns false, and every return of false sets it first
        problem = string.Empty;
        // The old type, renamed out of the way when a column moved off it is moved (G-395): what a composite move's function takes.
        var renamedType = graph.Nodes.TryGetValue(nodeId, out var typeNode) && typeNode.SemanticNode is TypeDefinition swappedType
            ? EnumSwapSql.Qualify(swappedType.SchemaName, EnumSwapRenameOperation.OldName(swappedType.Name))
            : null;
        foreach (var table in graph.ReplacedTables.Values.OrderBy(static table => table.Key, StringComparer.Ordinal))
        {
            var naming = table.Columns.Where(column => column.ReferencedTypes.Contains(nodeId, PgProj.Parser.SqlIdentifiers.NameComparer)).ToArray();
            if (naming.Length == 0 || !graph.IsTargetNode(table.Key))
            {
                continue; // a table the project drops is dropped before the type is renamed
            }

            // A column whose type is the type is moved; one whose default is all that names it keeps its type (G-392). A generated column that names it is neither.
            var using_ = naming.Where(column => types.IsOfType(column, nodeId)).ToArray();
            var defaultOnly = naming.Where(column => !types.IsOfType(column, nodeId) && !column.IsGenerated && !string.IsNullOrWhiteSpace(column.RawDefaultExpression)).ToArray();
            if (using_.Length > 0 && (table.PartitionOfTableName is not null || table.InheritsFrom.Count > 0))
            {
                problem = $"{table.Key} uses it and is a partition or an inheritance child, whose columns pgproj does not move on their own";
                return false;
            }

            if (using_.FirstOrDefault(column => table.PartitionKeyElements.Any(key => PgProj.Parser.SqlIdentifiers.NameComparer.Equals(key.Name, column.Name))) is { } key)
            {
                problem = $"{table.Key}.{key.Name} uses it and is a partition key, which cannot change type";
                return false;
            }

            var projectTable = graph.Nodes.TryGetValue(table.Key, out var node) ? node.SemanticNode as TableDefinition : null;
            // The project's column for a database column: the one of its name, or the one renamed from it. None when the publish drops the column (G-393).
            ColumnDefinition? Counterpart(ColumnDefinition column)
                => projectTable?.Columns.FirstOrDefault(candidate => PgProj.Parser.SqlIdentifiers.NameComparer.Equals(candidate.Name, column.Name))
                    ?? projectTable?.Columns.FirstOrDefault(candidate => candidate.RenamedFrom is { } renamedFrom
                        && PgProj.Parser.SqlIdentifiers.NameComparer.Equals(renamedFrom, column.Name));
            var dropped = new HashSet<string>(PgProj.Parser.SqlIdentifiers.NameComparer);
            foreach (var column in using_.Concat(defaultOnly))
            {
                if (projectTable is not null && Counterpart(column) is null)
                {
                    // Dropped before the old type, not moved, so a row holding a label the new type lacks does not stop the publish (G-393).
                    dropped.Add(column.Name);
                    columns.Add(new EnumSwapColumn(
                        table.SchemaName,
                        table.Name,
                        column.Name,
                        // Stryker disable once boolean : a dropped column is only dropped: its array flag is never read
                        false,
                        null,
                        // Stryker disable once boolean : a dropped column is only dropped: its live default is never read
                        false) { Dropped = true });
                }
            }

            foreach (var column in using_.Where(column => !dropped.Contains(column.Name)))
            {
                var projectColumn = Counterpart(column);
                // The same test the table's alter makes for a retype (G-362), so the column is moved once, by whichever of the two the test gives it to.
                var movedOff = projectColumn is not null
                    && !string.Equals(column.GetComparableTypeSignature(), projectColumn.GetComparableTypeSignature(), StringComparison.Ordinal);
                // Read from the old type under the name the rebuild gives it (G-395); the type is a column's own, never under a domain here.
                // Stryker disable once conditional,logical : a column not moved off has the same type on both sides, for which CompositeMove gives null anyway; the type's own node is always in the graph, so renamedType is never null; and always adding the brackets changes nothing for a single value, whose old column type only an array's move function and its drop would read
                var compositeMove = movedOff && renamedType is not null
                    ? types.CompositeMove(column, projectColumn!, renamedType + (IsArray(column) ? "[]" :
                        // Stryker disable once string : a single value's old column type is never read: only an array's move function and its drop read it
                        string.Empty))
                    : null;
                if (compositeMove?.Problem is { } moveProblem)
                {
                    problem = $"{table.Key}.{column.Name} moves from it to the composite type {compositeMove.NewTypeName}, which pgproj rebuilds by field name, and cannot here: {moveProblem}";
                    return false;
                }

                columns.Add(new EnumSwapColumn(
                    table.SchemaName,
                    table.Name,
                    column.Name,
                    IsArray(column),
                    projectColumn?.RawDefaultExpression,
                    !string.IsNullOrWhiteSpace(column.RawDefaultExpression))
                {
                    MovedToType = movedOff ? CreateOperation.BuildColumnTypeSql(projectColumn!) : null,
                    // Stryker disable once conditional : a column not moved off has the same type on both sides, for which For gives null anyway
                    MovedThrough = movedOff ? types.For(column, projectColumn!) : null,
                    CompositeMove = compositeMove,
                });
            }

            foreach (var column in defaultOnly.Where(column => !dropped.Contains(column.Name)))
            {
                var projectColumn = Counterpart(column);
                columns.Add(new EnumSwapColumn(
                    table.SchemaName,
                    table.Name,
                    column.Name,
                    // Stryker disable once boolean : a column whose default alone names the type is not moved, so its array flag is never read
                    false,
                    // Stryker disable once conditional : a generated column has no default expression, so reading it gives null as well
                    projectColumn is { IsGenerated: false } ? projectColumn.RawDefaultExpression : null,
                    true)
                {
                    DefaultOnly = true,
                });
            }

            // What uses a moved or dropped column is in the way of the swap, and is dropped before it.
            // Stryker disable once linq : leaving the dropped columns out changes nothing: the project no longer has a check or an index on a column it drops, and the table's own drop of the column drops a view that reads it
            var changed = using_.Select(static column => column.Name).Concat(dropped).ToHashSet(PgProj.Parser.SqlIdentifiers.NameComparer);
            // Stryker disable once equality : the >= 0 form adds an empty set for a table, which matches nothing that reads it
            if (changed.Count > 0)
            {
                byTable[table.Key] = changed;
            }
        }

        return true;
    }

    // Stryker disable once nullcoalescing,string : the parse and the live read both count a column's brackets in ArrayDimensions, so the text after it never decides, whichever form of it is read
    private static bool IsArray(ColumnDefinition column)
        => column.ArrayDimensions > 0 || (column.RawType ?? column.DataType ?? string.Empty).TrimEnd().EndsWith(']');

    /// <summary>
    /// The project's checks and indexes on the swapped columns that PostgreSQL cannot carry through the move (G-191, G-119): a <c>CHECK</c> that names the
    /// column, and an index with a predicate or an expression on it, which hold the old type's labels or fields. A plain index or key on the column is
    /// rebuilt by PostgreSQL itself. Each is dropped before the swap and created again after it.
    /// </summary>
    private static IEnumerable<ISemanticNode> SwapDependents(TypeSwap swap, DependencyGraph graph)
    {
        foreach (var node in graph.Nodes.Values)
        {
            // Stryker disable once block,statement : a check or index only the database has is one the publish drops, and the caller skips every dependent it drops
            if (!graph.IsTargetNode(node.NodeId))
            {
                continue;
            }

            switch (node.SemanticNode)
            {
                case ConstraintDefinition { ConstraintType: { } type } check
                    when string.Equals(type.Trim(), "CHECK", StringComparison.OrdinalIgnoreCase) && Uses(swap, check.SchemaName, check.TableName, check.ReferencedColumns):
                    yield return check;
                    break;
                // An expression key counts as a predicate does (G-345): NormalizedExpressions holds only the predicate's, so an index on ((c = 'r')) was
                // left for PostgreSQL to rebuild, which it cannot, since its expression compares the column with the old type.
                case IndexDefinition index
                    // Stryker disable once logical,equality : NormalizedExpressions holds only the predicate's expressions, so it is non-empty only when there is a predicate
                    when (index.RawPredicateExpression is not null || index.NormalizedExpressions.Count > 0 || index.KeyElements.Any(static key => key.RawExpression is not null))
                        && Uses(swap, index.SchemaName, index.TableName, index.ReferencedColumns):
                    yield return index;
                    break;
            }
        }
    }

    private static bool Uses(TypeSwap swap, string? schema, string? table, IReadOnlyList<string> referencedColumns)
    {
        // The table's key, and each column's name as the last part of its key, a name with a dot in it quoted there (G-376).
        // Stryker disable once conditional : the forms that skip the null and the unqualified key change nothing: every check and index the model holds names its table and its schema
        var key = string.IsNullOrEmpty(table) ? null : schema is null ? PgProj.Parser.SqlIdentifiers.KeyPart(table) : DatabaseModel.CreateKey(schema, table);
        return key is not null
            && swap.ColumnsByTable.TryGetValue(key, out var columns)
            && referencedColumns.Any(reference => columns.Contains(reference) || (PgProj.Parser.SqlIdentifiers.TrySplitLastKeyPart(reference, out _, out var name) ? columns.Contains(name) : columns.Contains(reference)));
    }
}

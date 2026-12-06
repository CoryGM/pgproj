namespace PgProj.Semantics;

/// <summary>
/// The partition indexes a project attaches to a partitioned table's index (<c>ALTER INDEX parent ATTACH PARTITION child</c>, G-414), checked once the model is built.
/// <list type="bullet">
/// <item><description>What PostgreSQL refuses is an error (the owner's decision Q10): a parent the project does not have; a child whose table is not a partition of the
/// parent's table; two children of one parent on one partition; and a child that is not equivalent to its parent: other keys (matched by column name, an expression by its
/// comparison form), another access method, uniqueness, <c>INCLUDE</c> list, predicate, operator class, or collation.</description></item>
/// <item><description>An index <c>ON ONLY</c> the parent that the indexes of some partitions are attached to, but not all, is deployed as written and stays invalid in
/// PostgreSQL: a warning names the partitions left without an index (Q5). An index <c>ON ONLY</c> with nothing attached is G-412's case and is not warned about.</description></item>
/// </list>
/// </summary>
internal sealed class PartitionIndexCheckPass
{
    public void Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        var children = model.Indexes.Values
            .Where(static index => index.AttachedTo is not null)
            .OrderBy(static index => index.Key, StringComparer.Ordinal)
            .ToArray();
        if (children.Length == 0)
        {
            return;
        }

        var valid = new List<IndexDefinition>();
        foreach (var child in children)
        {
            var statement = $"ALTER INDEX {DatabaseModel.ShownKey(child.AttachedTo!)} ATTACH PARTITION {DatabaseModel.ShownKey(child.Key)}";
            if (!model.Indexes.TryGetValue(child.AttachedTo!, out var parent))
            {
                diagnostics.Add(SemanticDiagnostics.Error(
                    $"{statement}: the project declares no index {DatabaseModel.ShownKey(child.AttachedTo!)} to attach it to.",
                    child.Location,
                    nameof(PartitionIndexCheckPass)));
                continue;
            }

            var childTable = TableKey(child);
            var parentTable = TableKey(parent);
            if (!model.Tables.TryGetValue(childTable, out var table) || PartitionParentKey(table) is not { } partitionOf
                || !PgProj.Parser.SqlIdentifiers.NameComparer.Equals(partitionOf, parentTable))
            {
                diagnostics.Add(SemanticDiagnostics.Error(
                    $"{statement}: {DatabaseModel.ShownKey(childTable)} is not a partition of {DatabaseModel.ShownKey(parentTable)}, so PostgreSQL refuses to attach its index to that table's index.",
                    child.Location,
                    nameof(PartitionIndexCheckPass)));
                continue;
            }

            if (Difference(parent, child) is { } difference)
            {
                diagnostics.Add(SemanticDiagnostics.Error(
                    $"{statement}: the index is not equivalent to the one it is attached to ({difference}), so PostgreSQL refuses to attach it. A partition's index must have the parent index's keys, access method, uniqueness, INCLUDE columns, predicate, operator classes, and collations.",
                    child.Location,
                    nameof(PartitionIndexCheckPass)));
                continue;
            }

            valid.Add(child);
        }

        foreach (var group in valid.GroupBy(child => (child.AttachedTo!, TableKey(child))).Where(static group => group.Count() > 1))
        {
            var names = group.Select(static child => DatabaseModel.ShownKey(child.Key)).ToArray();
            diagnostics.Add(SemanticDiagnostics.Error(
                $"The indexes {string.Join(" and ", names)} of the partition {DatabaseModel.ShownKey(group.Key.Item2)} are both attached to {DatabaseModel.ShownKey(group.Key.Item1)}; PostgreSQL attaches one index of each partition to a parent index.",
                group.First().Location,
                nameof(PartitionIndexCheckPass)));
        }

        foreach (var parent in model.Indexes.Values.Where(static index => index.IsOnly).OrderBy(static index => index.Key, StringComparer.Ordinal))
        {
            var attached = valid.Where(child => PgProj.Parser.SqlIdentifiers.NameComparer.Equals(child.AttachedTo, parent.Key)).Select(TableKey).ToHashSet(PgProj.Parser.SqlIdentifiers.NameComparer);
            if (attached.Count == 0)
            {
                continue;
            }

            var parentTable = TableKey(parent);
            var uncovered = model.Tables.Values
                .Where(table => PartitionParentKey(table) is { } of && PgProj.Parser.SqlIdentifiers.NameComparer.Equals(of, parentTable) && !attached.Contains(table.Key))
                .Select(static table => DatabaseModel.ShownKey(table.Key))
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (uncovered.Length > 0)
            {
                diagnostics.Add(SemanticDiagnostics.Warning(
                    $"The index {DatabaseModel.ShownKey(parent.Key)} is created ON ONLY {DatabaseModel.ShownKey(parentTable)} and the indexes of some partitions are attached to it, but not of {(uncovered.Length == 1 ? "the partition" : "the partitions")} {string.Join(", ", uncovered)}: "
                    + $"it is deployed as written, and PostgreSQL keeps it invalid{(parent.IsUnique ? " (and its uniqueness is not enforced there)" : string.Empty)} until an index of each partition is attached to it.",
                    parent.Location,
                    nameof(PartitionIndexCheckPass)));
            }
        }
    }

    /// <summary>The key of the table a partitioned table's partition belongs to; null for a table that is not a partition.</summary>
    internal static string? PartitionParentKey(TableDefinition table)
        => table.PartitionOfTableName is { } parent ? DatabaseModel.CreateKey(table.PartitionOfSchemaName ?? table.SchemaName, parent) : null;

    private static string TableKey(IndexDefinition index) => DatabaseModel.CreateKey(index.SchemaName, index.TableName ?? string.Empty);

    /// <summary>What makes <paramref name="child"/> not equivalent to <paramref name="parent"/>, as PostgreSQL compares them to attach one to the other; null when it is.</summary>
    private static string? Difference(IndexDefinition parent, IndexDefinition child)
    {
        if (!string.Equals(Method(parent), Method(child), StringComparison.Ordinal))
        {
            return $"access method {Method(child)}, not {Method(parent)}";
        }

        if (parent.IsUnique != child.IsUnique || parent.NullsNotDistinct != child.NullsNotDistinct)
        {
            return child.IsUnique == parent.IsUnique ? "NULLS NOT DISTINCT differs" : child.IsUnique ? "unique, while the parent's is not" : "not unique, while the parent's is";
        }

        var parentKeys = parent.KeyElements;
        var childKeys = child.KeyElements;
        if (parentKeys.Count != childKeys.Count || parentKeys.Zip(childKeys).Any(static pair => !SameKey(pair.First, pair.Second)))
        {
            return $"keys ({Describe(childKeys)}), not ({Describe(parentKeys)})";
        }

        for (var position = 0; position < parentKeys.Count; position++)
        {
            if (!SameStated(OperatorClass(parentKeys[position].OperatorClassName), OperatorClass(childKeys[position].OperatorClassName)))
            {
                return $"operator class {childKeys[position].OperatorClassName ?? "default"} of key {position + 1}, not {parentKeys[position].OperatorClassName ?? "default"}";
            }

            if (parentKeys[position].CollationName is { } parentCollation && childKeys[position].CollationName is { } childCollation && !CollationNames.Same(parentCollation, childCollation))
            {
                return $"collation {childCollation} of key {position + 1}, not {parentCollation}";
            }
        }

        if (!parent.IncludeColumns.SequenceEqual(child.IncludeColumns, StringComparer.Ordinal))
        {
            return $"include ({string.Join(", ", child.IncludeColumns)}), not ({string.Join(", ", parent.IncludeColumns)})";
        }

        if (!string.Equals(Predicate(parent), Predicate(child), StringComparison.Ordinal))
        {
            return $"predicate {(child.RawPredicateExpression is null ? "none" : $"WHERE {child.RawPredicateExpression}")}, not {(parent.RawPredicateExpression is null ? "none" : $"WHERE {parent.RawPredicateExpression}")}";
        }

        return null;
    }

    private static string Method(IndexDefinition index) => string.IsNullOrWhiteSpace(index.AccessMethod) ? "btree" : index.AccessMethod.Trim().ToLowerInvariant();

    private static bool SameKey(IndexKeyElementDefinition parent, IndexKeyElementDefinition child)
        => parent.Name is not null || child.Name is not null
            ? string.Equals(parent.Name, child.Name, StringComparison.Ordinal)
            : string.Equals(parent.NormalizedExpression ?? parent.RawExpression, child.NormalizedExpression ?? child.RawExpression, StringComparison.Ordinal);

    private static string Describe(IReadOnlyList<IndexKeyElementDefinition> keys) => string.Join(", ", keys.Select(static key => key.Name ?? $"({key.RawExpression})"));

    private static string? Predicate(IndexDefinition index)
        => string.IsNullOrWhiteSpace(index.RawPredicateExpression) ? null : index.NormalizedPredicateExpression ?? index.RawPredicateExpression;

    /// <summary>An operator class's name for comparison: without quotes, and without a <c>pg_catalog</c> or <c>public</c> schema; null when none is stated.</summary>
    private static string? OperatorClass(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var parts = PgProj.Parser.SqlIdentifiers.SplitKey(name);
        return parts.Count == 2 && parts[0] is "pg_catalog" or "public" ? parts[1] : string.Join('.', parts);
    }

    /// <summary>Two values the same when both are stated; one left unstated may be the default the other names, which only the server knows.</summary>
    private static bool SameStated(string? first, string? second) => first is null || second is null || string.Equals(first, second, StringComparison.Ordinal);
}

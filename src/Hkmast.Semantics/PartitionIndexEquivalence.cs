namespace Hkmast.Semantics;

/// <summary>
/// Whether a partition's index is equivalent to an index of its partitioned table, as PostgreSQL compares them (G-414, G-422): the same keys (matched by column name, an
/// expression by its comparison form), access method, uniqueness, <c>INCLUDE</c> list, predicate, operator classes, and collations. PostgreSQL attaches only an equivalent index
/// (<c>ALTER INDEX ... ATTACH PARTITION</c>), and a whole index created on a partitioned table adopts an equivalent index a partition already has that is attached to nothing.
/// </summary>
public static class PartitionIndexEquivalence
{
    /// <summary>Whether <paramref name="child"/> is equivalent to <paramref name="parent"/>.</summary>
    public static bool AreEquivalent(IndexDefinition parent, IndexDefinition child) => Difference(parent, child) is null;

    /// <summary>What makes <paramref name="child"/> not equivalent to <paramref name="parent"/>, as PostgreSQL compares them to attach one to the other; null when it is.</summary>
    public static string? Difference(IndexDefinition parent, IndexDefinition child)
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
                return $"operator class {childKeys[position].OperatorClassName ??
                    // Stryker disable once string : operator classes are compared only when both are stated (SameStated), so the fallback is never written
                    "default"} of key {position + 1}, not {parentKeys[position].OperatorClassName ??
                    // Stryker disable once string : operator classes are compared only when both are stated (SameStated), so the fallback is never written
                    "default"}";
            }

            if (!SameCollation(parentKeys[position], childKeys[position]))
            {
                return $"collation {StoredCollation(childKeys[position]) ?? "of the column"} of key {position + 1}, not {StoredCollation(parentKeys[position]) ?? "the column's"}";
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

    private static string Method(IndexDefinition index)
        // Stryker disable once conditional,string : the parser sets every index's access method (btree when none is written), so the fallback is never used (an always-btree method is caught by PartitionIndexCheckSemanticsTests)
        => string.IsNullOrWhiteSpace(index.AccessMethod) ? "btree" : index.AccessMethod.Trim().ToLowerInvariant();

    private static bool SameKey(IndexKeyElementDefinition parent, IndexKeyElementDefinition child)
        // Stryker disable once logical : a key is a column (a name and no expression) or an expression (no name), so with one name missing the expressions differ just as the names do
        => StoredName(parent) is not null || StoredName(child) is not null
            ? string.Equals(StoredName(parent), StoredName(child), StringComparison.Ordinal)
            : string.Equals(parent.NormalizedExpression ?? parent.RawExpression, child.NormalizedExpression ?? child.RawExpression, StringComparison.Ordinal);

    /// <summary>
    /// The column a key is stored as: its name, or for a key with a top-level <c>COLLATE</c> the column under it (<c>((b COLLATE "C"))</c> is the column <c>b</c>,
    /// as PostgreSQL stores it, G-351, G-479); null for an expression. An expression under such a <c>COLLATE</c> is compared without it (its comparison form).
    /// </summary>
    private static string? StoredName(IndexKeyElementDefinition key) => key.HasTopLevelCollate ? key.CollatedColumnName : key.Name;

    /// <summary>
    /// Whether two keys have one collation. A column key's is stated only when it is not the column's own (G-155 leaves that one out), so none is the column's own
    /// and the two compare as they are: <c>(b)</c> and <c>(b COLLATE "C")</c> differ (G-479). An expression's collation comes from what it is made of, which is not
    /// worked out here, so one left unstated may be the one the other names: they are compared only when both are stated.
    /// </summary>
    private static bool SameCollation(IndexKeyElementDefinition parent, IndexKeyElementDefinition child)
    {
        var parentCollation = StoredCollation(parent);
        var childCollation = StoredCollation(child);
        return StoredName(parent) is not null
            ? parentCollation is null ? childCollation is null : childCollation is not null && CollationNames.Same(parentCollation, childCollation)
            : parentCollation is null || childCollation is null || CollationNames.Same(parentCollation, childCollation);
    }

    /// <summary>The collation a key is stored with: the one written after it, or for a key with a top-level <c>COLLATE</c> the one PostgreSQL takes from it (G-479).</summary>
    private static string? StoredCollation(IndexKeyElementDefinition key) => key.HasTopLevelCollate ? key.CollatedCollationName : key.CollationName;

    private static string Describe(IReadOnlyList<IndexKeyElementDefinition> keys) => string.Join(", ", keys.Select(static key => key.Name ?? $"({key.RawExpression})"));

    private static string? Predicate(IndexDefinition index)
        // Stryker disable once conditional : an index without a predicate has neither its text nor its comparison form, so both give null
        => string.IsNullOrWhiteSpace(index.RawPredicateExpression) ? null : index.NormalizedPredicateExpression ?? index.RawPredicateExpression;

    /// <summary>An operator class's name for comparison: without quotes, and without a <c>pg_catalog</c> or <c>public</c> schema; null when none is stated.</summary>
    private static string? OperatorClass(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var parts = Hkmast.Parser.SqlIdentifiers.SplitKey(name);
        return parts.Count == 2 && parts[0] is "pg_catalog" or "public" ? parts[1] : string.Join('.', parts);
    }

    /// <summary>Two values the same when both are stated; one left unstated may be the default the other names, which only the server knows.</summary>
    private static bool SameStated(string? first, string? second) => first is null || second is null || string.Equals(first, second, StringComparison.Ordinal);
}

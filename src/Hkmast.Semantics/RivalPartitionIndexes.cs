using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Whole indexes on a partitioned table that have a rival there (G-423): another whole index on the same table equivalent to it, as PostgreSQL compares them
/// (<see cref="PartitionIndexEquivalence"/>), such as one that differs only in key order (<c>ASC</c>/<c>DESC</c>, <c>NULLS FIRST</c>/<c>LAST</c>), which PostgreSQL does not
/// compare. A whole <c>CREATE INDEX</c> on the table adopts an equivalent index a partition has that is attached to nothing, so either one could take the index of the other's
/// that the project attaches on a partition. Publish creates each such index <c>ON ONLY</c> the table instead, attaches the partitions' indexes the project declares by name,
/// and gives every other partition an index PostgreSQL names, attached to it: nothing is adopted. The dependency graph and the script generator both decide by this class.
/// </summary>
public static class RivalPartitionIndexes
{
    /// <summary>
    /// True when <paramref name="index"/> is created <c>ON ONLY</c> its table for having a rival: a whole index on a partitioned table, with another whole index among
    /// <paramref name="indexes"/> on the same table equivalent to it. Not when a partition at any depth is a foreign table, which takes no index, so an index <c>ON ONLY</c>
    /// the table could never be made valid by attaching.
    /// </summary>
    /// <param name="index">The index.</param>
    /// <param name="tables">The model's tables, by key.</param>
    /// <param name="indexes">The model's indexes.</param>
    public static bool IsCreatedOnOnly(IndexDefinition index, IReadOnlyDictionary<string, TableDefinition> tables, IEnumerable<IndexDefinition> indexes)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(tables);
        ArgumentNullException.ThrowIfNull(indexes);
        if (index.IsOnly || index.CopiedByLike is not null || index.TableName is null)
        {
            return false;
        }

        var tableKey = DatabaseModel.CreateKey(index.SchemaName, index.TableName);
        if (!tables.TryGetValue(tableKey, out var table) || table.PartitionStrategy is null)
        {
            return false;
        }

        var hasRival = indexes.Any(other => !other.IsOnly && other.CopiedByLike is null
            && !SqlIdentifiers.NameComparer.Equals(other.Key, index.Key)
            && SqlIdentifiers.NameComparer.Equals(DatabaseModel.CreateKey(other.SchemaName,
                // Stryker disable once string : an index always has a table (the parser and the live read both set it), so the fallback is never used
                other.TableName ?? string.Empty), tableKey)
            && PartitionIndexEquivalence.AreEquivalent(index, other));
        return hasRival && !HasForeignPartition(tableKey, tables);
    }

    /// <summary>The partitions of the table <paramref name="tableKey"/> among <paramref name="tables"/>, in key order.</summary>
    public static IReadOnlyList<TableDefinition> PartitionsOf(string tableKey, IReadOnlyDictionary<string, TableDefinition> tables)
    {
        ArgumentNullException.ThrowIfNull(tableKey);
        ArgumentNullException.ThrowIfNull(tables);
        return tables.Values
            .Where(table => table.PartitionOfTableName is { } parentName
                && SqlIdentifiers.NameComparer.Equals(DatabaseModel.CreateKey(
                    // Stryker disable once nullcoalescing : the parser gives every PARTITION OF its parent's schema (DefaultSchema.Apply), and the live read sets it, so the table's own is never needed (the other two forms are caught by PartitionIndexCheckSemanticsTests)
                    table.PartitionOfSchemaName ?? table.SchemaName, parentName), tableKey))
            .OrderBy(static table => table.Key, StringComparer.Ordinal)
            .ToList();
    }

    private static bool HasForeignPartition(string tableKey, IReadOnlyDictionary<string, TableDefinition> tables)
    {
        // Stryker disable once initializer,collectionexpression : the table is not a partition of its own descendants (PostgreSQL refuses a cycle), so it is never met again below
        var seen = new HashSet<string>(SqlIdentifiers.NameComparer) { tableKey };
        var pending = new Queue<string>([tableKey]);
        while (pending.TryDequeue(out var current))
        {
            foreach (var partition in PartitionsOf(current, tables))
            {
                if (partition.IsForeign)
                {
                    return true;
                }

                if (seen.Add(partition.Key))
                {
                    pending.Enqueue(partition.Key);
                }
            }
        }

        return false;
    }
}

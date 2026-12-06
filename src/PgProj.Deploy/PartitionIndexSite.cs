namespace PgProj.Deploy;

/// <summary>
/// A partition that gets an index of a whole index created <c>ON ONLY</c> its partitioned table for having a rival there (G-423, <see cref="CreateOperation.PartitionSites"/>):
/// PostgreSQL names the index, and it is attached to the index above it. A partition that is itself partitioned gets its index <c>ON ONLY</c> it, and each of
/// <paramref name="Partitions"/> gets one under it.
/// </summary>
/// <param name="SchemaName">The partition's schema.</param>
/// <param name="TableName">The partition's name.</param>
/// <param name="IsPartitioned">True when the partition is itself partitioned.</param>
/// <param name="Partitions">The partition's own partitions, when it is partitioned; empty otherwise.</param>
public sealed record PartitionIndexSite(string? SchemaName, string TableName, bool IsPartitioned, IReadOnlyList<PartitionIndexSite> Partitions);

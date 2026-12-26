namespace Hkmast.Semantics;

/// <summary>
/// A partition's <c>CREATE TABLE ... PARTITION OF parent ...</c> never lists its own columns (G-24c) — they are inherited from
/// the parent, which <see cref="ColumnPass"/> has already populated by the time this runs. PostgreSQL's own catalog treats a
/// partition the same way a live-loaded table already does here: each partition physically has its own attribute rows (verified
/// on a real server), not a reference to the parent's. This copies the parent's columns onto a childless partition, re-keyed to
/// the child's own identity, so every later pass (defaults, dependency resolution, the binder, diff) sees a table with real
/// columns without needing its own partition-awareness.
/// </summary>
internal sealed class PartitionColumnInheritancePass
{
    public DatabaseModel Execute(DatabaseModel model)
    {
        // Stryker disable once statement : the pass is internal and SemanticPipeline, its only caller, never passes null
        ArgumentNullException.ThrowIfNull(model);

        var tables = new Dictionary<string, TableDefinition>(model.Tables, Hkmast.Parser.SqlIdentifiers.NameComparer);
        // A partition made first and attached lists its own columns; one made with PARTITION OF lists none and takes its parent's below.
        var attached = tables.Values.Where(static table => !string.IsNullOrWhiteSpace(table.PartitionOfTableName) && table.Columns.Count > 0).Select(static table => table.Key).ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var diagnostics = new List<SemanticDiagnostic>();

        // A sub-partitioned child (itself further partitioned into partitions) needs its own columns filled in from its
        // immediate parent before its children can inherit from it, so this may need more than one pass over the whole set.
        bool filledAny;
        var remainingPasses = tables.Count;
        do
        {
            filledAny = false;
            foreach (var table in tables.Values.ToArray())
            {
                if (string.IsNullOrWhiteSpace(table.PartitionOfTableName) || table.Columns.Count > 0)
                {
                    continue;
                }

                var parentKey = DatabaseModel.CreateKey(table.PartitionOfSchemaName, table.PartitionOfTableName);
                if (!tables.TryGetValue(parentKey, out var parent) || parent.Columns.Count == 0)
                {
                    continue;
                }

                tables[table.Key] = table with { Columns = InheritColumns(table, parent) };
                filledAny = true;
            }
        }
        while (
            // Stryker disable once logical,equality,update : each pass gives a partition with no columns its parent's (never none), so the loop ends with the first pass that fills none; the count is only a guard that is never reached, and one pass more changes nothing (stopping after the first pass is caught by InheritedColumnSemanticsTests)
            filledAny && remainingPasses-- > 0);

        // A partition that lists its own columns (made first and attached, G-236) and names a NOT NULL constraint other than its parent's keeps that name only if it is created that way (G-264).
        foreach (var listed in tables.Values.ToArray())
        {
            var table = listed;
            TableDefinition? parent = null;
            if (string.IsNullOrWhiteSpace(table.PartitionOfTableName) || table.Columns.Count == 0
                || !tables.TryGetValue(DatabaseModel.CreateKey(table.PartitionOfSchemaName, table.PartitionOfTableName), out parent))
            {
                continue;
            }

            if (attached.Contains(table.Key) && parent.Columns.Count > 0 && !TakesUnknownColumns(model, table) && !TakesUnknownColumns(model, parent))
            {
                table = tables[table.Key] = CheckAttachedColumns(table, parent, diagnostics);
            }

            // Or lists its columns in an order of its own, which PARTITION OF cannot give it (G-297): a partition made first has the order it was written in, and PostgreSQL cannot reorder columns.
            if (table.Columns.Any(column => NamesAnotherNotNull(column, parent)) || ColumnOrderDiffers(table, parent))
            {
                tables[table.Key] = table with { PartitionKeepsOwnColumns = true };
            }
        }

        return diagnostics.Count == 0 ? model with { Tables = tables } : model with { Tables = tables, Diagnostics = [.. model.Diagnostics, .. diagnostics] };
    }

    /// <summary>
    /// A partition made first and attached must have its parent's columns, no more and no fewer, each of the same type and collation, NOT NULL where the parent's
    /// is, generated where the parent's is and of the same kind, and none an identity (G-477). PostgreSQL refuses the attach otherwise (<c>table "r1" contains column
    /// "z" not found in parent "r"</c>, <c>child table is missing column "b"</c>, <c>child table "r1" has different type for column "b"</c>, ...), and the partition
    /// was deployed with its parent's columns instead. A column the parent gets by <c>ALTER TABLE ... ADD COLUMN</c> PostgreSQL also adds to the partitions attached
    /// before it, so a partition that lacks one gets it here; so does a NOT NULL constraint of the parent's own, which <c>ALTER TABLE</c> may add after the attach. The project's files have no order between them, so which came first is not known; the partition is given the benefit of the doubt.
    /// </summary>
    private static TableDefinition CheckAttachedColumns(TableDefinition table, TableDefinition parent, List<SemanticDiagnostic> diagnostics)
    {
        var shown = $"{DatabaseModel.ShownKey(table.Key)}";
        var parentShown = DatabaseModel.ShownKey(parent.Key);
        void Report(string reason)
            => diagnostics.Add(SemanticDiagnostics.Error($"Partition {shown} of {parentShown}: {reason}.", table.Location, nameof(PartitionColumnInheritancePass)));

        var columns = table.Columns.ToArray();
        for (var index = 0; index < columns.Length; index++)
        {
            var column = columns[index];
            var parentColumn = parent.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, column.Name, StringComparison.Ordinal));
            if (parentColumn is null)
            {
                Report($"column {column.Name} is not a column of {parentShown}; a partition may have only its parent's columns");
                continue;
            }

            if (!SameType(column, parentColumn))
            {
                Report($"column {column.Name} has a different type from {parentShown}'s");
            }
            else if (!string.Equals(Collation(column.CollationName), Collation(parentColumn.CollationName), StringComparison.Ordinal))
            {
                Report($"column {column.Name} has a different collation from {parentShown}'s");
            }

            if (parentColumn.IsGenerated != column.IsGenerated)
            {
                Report(parentColumn.IsGenerated
                    ? $"column {column.Name} must be a generated column, as {parentShown}'s is"
                    : $"column {column.Name} must not be a generated column, as {parentShown}'s is not");
            }
            else if (parentColumn.IsGenerated && parentColumn.IsVirtual != column.IsVirtual)
            {
                Report($"column {column.Name} is {(column.IsVirtual ? "VIRTUAL" : "STORED")}, but {parentShown}'s is {(parentColumn.IsVirtual ? "VIRTUAL" : "STORED")}");
            }

            if (!string.IsNullOrWhiteSpace(column.IdentityGeneration))
            {
                Report($"column {column.Name} is an identity column, which a partition that is attached may not have");
            }
            else if (column.AllowsNull && !parentColumn.AllowsNull && !parentColumn.IsNotNullSetApart)
            {
                Report($"column {column.Name} must be NOT NULL, as {parentShown}'s is");
            }
            else if (column.AllowsNull && !parentColumn.AllowsNull)
            {
                // The parent's own NOT NULL constraint, which PostgreSQL gives the partition when it is added after the attach: the partition has it under the parent's name.
                columns[index] = column with
                {
                    IsNullable = false,
                    NotNullName = parentColumn.NotNullName,
                    NotNullIsNotValid = parentColumn.NotNullIsNotValid,
                    NotNullConstraintName = parentColumn.NotNullConstraintName,
                };
            }
        }

        var added = new List<ColumnDefinition>();
        foreach (var parentColumn in parent.Columns.Where(candidate => !columns.Any(column => string.Equals(column.Name, candidate.Name, StringComparison.Ordinal))))
        {
            if (parentColumn.IsAddedByAlter)
            {
                added.Add(InheritColumns(table, parent).Single(column => string.Equals(column.Name, parentColumn.Name, StringComparison.Ordinal)));
            }
            else
            {
                Report($"it lacks column {parentColumn.Name} of {parentShown}; a partition must have all its parent's columns");
            }
        }

        return table with { Columns = [.. columns, .. added] };
    }

    /// <summary>Whether two columns have one type as PostgreSQL compares them: the base type (by any of its names), the modifiers, array or not, and interval fields.</summary>
    private static bool SameType(ColumnDefinition column, ColumnDefinition other)
        => string.Equals(ColumnTypeNormalizer.NormalizeBaseTypeForColumnComparison(column.DataType), ColumnTypeNormalizer.NormalizeBaseTypeForColumnComparison(other.DataType), StringComparison.Ordinal)
            && ColumnTypeNormalizer.NormalizeModifiers(column.DataType, column.TypeModifiers).SequenceEqual(ColumnTypeNormalizer.NormalizeModifiers(other.DataType, other.TypeModifiers), StringComparer.Ordinal)
            && column.ArrayDimensions > 0 == other.ArrayDimensions > 0
            && string.Equals(column.IntervalFields, other.IntervalFields, StringComparison.OrdinalIgnoreCase);

    /// <summary>A column's collation as PostgreSQL compares it: unquoted, without <c>pg_catalog.</c>, and none for the type's default.</summary>
    private static string? Collation(string? name)
    {
        var bare = name?.Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
        if (bare is not null && bare.StartsWith("pg_catalog.", StringComparison.Ordinal))
        {
            bare = bare["pg_catalog.".Length..];
        }

        return string.IsNullOrEmpty(bare) || string.Equals(bare, "default", StringComparison.Ordinal) ? null : bare;
    }

    /// <summary>Whether the table copies columns with <c>LIKE</c> from something the project does not declare as a table or a composite type, so its columns are not all known.</summary>
    private static bool TakesUnknownColumns(DatabaseModel model, TableDefinition table)
        => table.LikeClauses.Any(like => DatabaseModel.CreateKey(like.SchemaName, like.Name) is var source
            && !model.Tables.ContainsKey(source)
            && !model.Types.ContainsKey(source));

    /// <summary>True when the partition lists the same columns as its parent in another order. A partition that lists fewer or other columns is not compared (PostgreSQL refuses to attach it).</summary>
    private static bool ColumnOrderDiffers(TableDefinition table, TableDefinition parent)
    {
        var own = table.Columns.Select(static column => column.Name).ToArray();
        var inherited = parent.Columns.Select(static column => column.Name).ToArray();
        return own.Length == inherited.Length
            && own.OrderBy(static name => name, StringComparer.Ordinal).SequenceEqual(inherited.OrderBy(static name => name, StringComparer.Ordinal), StringComparer.Ordinal)
            && !own.SequenceEqual(inherited, StringComparer.Ordinal);
    }

    private static bool NamesAnotherNotNull(ColumnDefinition column, TableDefinition parent)
    {
        if (column.AllowsNull || column.NotNullName is not { Length: > 0 } name)
        {
            return false;
        }

        var parentColumn = parent.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, column.Name, StringComparison.Ordinal));
        var parentName = parentColumn is { AllowsNull: false } ? parentColumn.NotNullName ?? $"{parent.Name}_{column.Name}_not_null" : null;
        return !string.Equals(name, parentName, StringComparison.Ordinal);
    }

    private static IReadOnlyList<ColumnDefinition> InheritColumns(TableDefinition child, TableDefinition parent)
        => parent.Columns
            .Select(column => column with
            {
                Key = DatabaseModel.CreateColumnKey(child.SchemaName, child.Name, column.Name),
                SchemaName = child.SchemaName,
                TableName = child.Name,
                // A partition's NOT NULL is its parent's constraint under the parent's name, with no comment of its own (G-235).
                NotNullComment = null,
                NotNullCommentStated = false,
                // Nor is its parent's identity its own: PostgreSQL changes it on the parent alone, and a partition written as a table cannot state it (G-438).
                IdentityGeneration = null,
            })
            .ToArray();
}

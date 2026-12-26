using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// A child's own default for a column it only inherits (G-237): <c>ALTER TABLE ONLY child ALTER COLUMN c SET DEFAULT x</c>. The child lists no such column, so
/// <see cref="TableDefinition.InheritedColumnDefaults"/> carries the default until the child has its parents' columns; this sets it on the inherited column (or clears it, for
/// <c>DROP DEFAULT</c>) and marks the column <see cref="ColumnDefinition.OverridesInheritedDefault"/>. A child's own NOT NULL constraint on an inherited column
/// (<c>CONSTRAINT foo NOT NULL a</c>, PostgreSQL 18; G-253) is applied the same way and marks <see cref="ColumnDefinition.OwnsInheritedNotNull"/>. Runs after <see cref="TableInheritancePass"/>, before the passes that read defaults.
/// </summary>
internal sealed class InheritedColumnDefaultPass
{
    public DatabaseModel Execute(DatabaseModel model, IEnumerable<SqlSyntaxTree> trees)
    {
        // Stryker disable once statement : the pass is internal and SemanticPipeline, its only caller, never passes null
        ArgumentNullException.ThrowIfNull(model);

        // Stryker disable once equality : a shortcut only: a table with nothing of its child's own to apply comes out of the loop below with the same columns
        if (!model.Tables.Values.Any(static table => table.InheritedColumnDefaults.Count > 0 || table.InheritedColumnNotNulls.Count > 0 || table.InheritedColumnComments.Count > 0))
        {
            return model;
        }

        var tables = new Dictionary<string, TableDefinition>(model.Tables, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var diagnostics = new List<SemanticDiagnostic>();
        // Stryker disable once equality : a table with nothing of its child's own to apply comes out of the loop with the same columns
        foreach (var table in tables.Values.Where(static table => table.InheritedColumnDefaults.Count > 0 || table.InheritedColumnNotNulls.Count > 0 || table.InheritedColumnComments.Count > 0).ToArray())
        {
            var columns = table.Columns.ToArray();
            foreach (var notNull in table.InheritedColumnNotNulls)
            {
                // A partition's columns are its parent's too (G-266).
                var notNullIndex = Array.FindIndex(columns, column => string.Equals(column.Name, notNull.ColumnName, StringComparison.Ordinal)
                    && (column.InheritedFromTable is not null || !string.IsNullOrWhiteSpace(table.PartitionOfTableName)));
                if (notNullIndex < 0)
                {
                    diagnostics.Add(MissingColumn(model, table, $"NOT NULL on {table.SchemaName}.{table.Name}.{notNull.ColumnName}", notNull.ColumnName, PlaceOf(notNull.Place, table)));
                    continue;
                }

                // The child's own constraint on the inherited column (G-253): its own name, and NO INHERIT when written.
                columns[notNullIndex] = columns[notNullIndex] with
                {
                    IsNullable = false,
                    NotNullName = notNull.Name ?? columns[notNullIndex].NotNullName,
                    NotNullNoInherit = notNull.NoInherit,
                    OwnsInheritedNotNull = true,
                    // A partition's NOT VALID one (G-467), added after the partition exists.
                    NotNullIsNotValid = notNull.IsNotValid,
                    NotNullConstraintName = notNull.IsNotValid ? notNull.Name : columns[notNullIndex].NotNullConstraintName,
                };
            }

            foreach (var change in table.InheritedColumnDefaults)
            {
                var index = Array.FindIndex(columns, column => string.Equals(column.Name, change.ColumnName, StringComparison.Ordinal)
                    && (column.InheritedFromTable is not null || !string.IsNullOrWhiteSpace(table.PartitionOfTableName)));
                if (index < 0)
                {
                    diagnostics.Add(MissingColumn(
                        model,
                        table,
                        change.IsInPartitionOfList
                            ? $"PARTITION OF list of {table.SchemaName}.{table.Name}, DEFAULT of {change.ColumnName}"
                            : $"ALTER TABLE {table.SchemaName}.{table.Name} ALTER COLUMN {change.ColumnName} SET/DROP DEFAULT",
                        change.ColumnName,
                        PlaceOf(change.Place, table)));
                    continue;
                }

                var column = columns[index];
                columns[index] = column with
                {
                    RawDefaultExpression = change.RawExpression,
                    OverridesInheritedDefault = true,
                    DefaultExpressionNode = null,
                    // Stryker disable once conditional : every column the pipeline builds has its declaration node (ColumnPass sets it, the inheritance passes copy it), so the null branch is never taken (the other way round is caught by InheritedColumnSemanticsTests)
                    DeclarationNode = column.DeclarationNode is null
                        ? null
                        : column.DeclarationNode with { RawDefaultExpression = change.RawExpression, DefaultExpressionAst = change.ExpressionAst },
                };
            }

            foreach (var (columnName, comment) in table.InheritedColumnComments)
            {
                var commentIndex = Array.FindIndex(columns, column => string.Equals(column.Name, columnName, StringComparison.Ordinal)
                    && (column.InheritedFromTable is not null || !string.IsNullOrWhiteSpace(table.PartitionOfTableName)));
                if (commentIndex < 0)
                {
                    diagnostics.Add(MissingColumn(model, table, $"COMMENT ON COLUMN {table.SchemaName}.{table.Name}.{columnName}", columnName, PlaceOfComment(trees, table, columnName)));
                    continue;
                }

                // The child's own comment on the column (G-468); PostgreSQL keeps one per table.
                columns[commentIndex] = columns[commentIndex] with { Comment = comment };
            }

            tables[table.Key] = table with { Columns = columns };
        }

        return model with { Tables = tables, Diagnostics = [.. model.Diagnostics, .. diagnostics] };
    }

    /// <summary>
    /// A statement about a column the table does not have (G-492), which PostgreSQL refuses: an error at the statement; a warning only when the table takes columns from
    /// somewhere the project does not declare, where the column may be.
    /// </summary>
    private static SemanticDiagnostic MissingColumn(DatabaseModel model, TableDefinition table, string statement, string columnName, SemanticLocation? place)
    {
        var message = $"{statement}: table {DatabaseModel.ShownKey(table.Key)} has no column {SqlIdentifiers.KeyPart(columnName)}";
        return AllColumnsAreKnown(model, table)
            ? SemanticDiagnostics.Error($"{message}.", place ?? table.Location, nameof(InheritedColumnDefaultPass))
            : SemanticDiagnostics.Warning($"{message} the project knows of, so it is ignored.", place ?? table.Location, nameof(InheritedColumnDefaultPass));
    }

    /// <summary>Whether the table's columns are all in the model: none come from a parent, or a <c>LIKE</c> source, that the project does not declare.</summary>
    internal static bool AllColumnsAreKnown(DatabaseModel model, TableDefinition table) => AllColumnsAreKnown(model, table, new HashSet<string>(SqlIdentifiers.NameComparer));

    private static bool AllColumnsAreKnown(DatabaseModel model, TableDefinition table, HashSet<string> seen)
    {
        if (!seen.Add(table.Key))
        {
            return true;
        }

        var parents = string.IsNullOrWhiteSpace(table.PartitionOfTableName)
            ? table.InheritsFrom
            : [DatabaseModel.CreateKey(table.PartitionOfSchemaName ?? table.SchemaName, table.PartitionOfTableName)];
        return table.LikeClauses.All(like => DatabaseModel.CreateKey(like.SchemaName, like.Name) is var source && (model.Tables.ContainsKey(source) || model.Types.ContainsKey(source)))
            && parents.All(parent => model.Tables.TryGetValue(parent, out var parentTable) && AllColumnsAreKnown(model, parentTable, seen));
    }

    /// <summary>What a partition's own element list says is in the partition's file, which the parser does not know.</summary>
    private static SemanticLocation? PlaceOf(SourcePlace? place, TableDefinition table) => place is null ? null : SemanticLocation.Of(place.FilePath ?? table.Location?.FilePath, place.Range);

    private static SemanticLocation? PlaceOfComment(IEnumerable<SqlSyntaxTree> trees, TableDefinition table, string columnName)
        => trees
            .SelectMany(static tree => tree.ObjectComments.Select(node => (tree.FilePath, Node: node)))
            .Where(comment => comment.Node.ObjectKind == "Column"
                && string.Equals(comment.Node.ColumnName, columnName, StringComparison.Ordinal)
                && comment.Node.TableName is { } name
                && SqlIdentifiers.NameComparer.Equals(DatabaseModel.CreateKey(comment.Node.SchemaName, name), table.Key))
            .Select(static comment => SemanticLocation.Of(comment.FilePath, comment.Node.Range))
            .FirstOrDefault();
}

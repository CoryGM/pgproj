using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Reports a <c>COMMENT ON TABLE</c>, <c>COMMENT ON COLUMN</c>, or <c>COMMENT ON INDEX</c> whose target the project does not have (G-475). The passes that apply
/// comments passed such a comment over, so <c>build</c> said nothing and <c>publish</c> failed on the server, which refuses it ("column "zz" of relation
/// "public.t" does not exist", "relation "public.nothing" does not exist"). Like any missing reference, it is an error in the project's schemas and a warning
/// outside them (<see cref="SchemaScopeSeverity"/>).
/// <para>
/// Runs after <see cref="ConstraintPass"/>, when every table's columns, the indexes, and the key constraints (whose index a comment may name) are known. A comment
/// on a column of a table that takes columns from a parent, a partitioned table, or a <c>LIKE</c> source hkmast cannot read is left to
/// <see cref="InheritedColumnDefaultPass"/>, which warns about it, or passed over, since the column may be there.
/// </para>
/// </summary>
internal static class CommentTargetCheck
{
    public static DatabaseModel Apply(DatabaseModel model, IEnumerable<SqlSyntaxTree> trees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(trees);

        var diagnostics = new List<SemanticDiagnostic>(model.Diagnostics);
        var reported = false;
        foreach (var tree in trees)
        {
            foreach (var node in tree.ObjectComments)
            {
                if (Problem(model, node) is not { } problem)
                {
                    continue;
                }

                var location = SemanticLocation.Of(tree.FilePath, node.Range) ?? new SemanticLocation(tree.FilePath, null);
                var message = $"COMMENT ON {problem.Statement}: {problem.Reason}.";
                diagnostics.Add(SchemaScopeSeverity.ForReference(model, node.SchemaName) == SemanticDiagnosticSeverity.Warning
                    ? SemanticDiagnostics.Warning(message, location, nameof(CommentTargetCheck))
                    : SemanticDiagnostics.Error(message, location, nameof(CommentTargetCheck)));
                reported = true;
            }
        }

        return reported ? model with { Diagnostics = diagnostics } : model;
    }

    private static (string Statement, string Reason)? Problem(DatabaseModel model, ObjectCommentNode node)
    {
        if (node.TableName is null)
        {
            return null;
        }

        var key = DatabaseModel.CreateKey(node.SchemaName, node.TableName);
        var shown = DatabaseModel.ShownKey(key);
        switch (node.ObjectKind)
        {
            case "Table":
                return model.Tables.ContainsKey(key) || model.Views.ContainsKey(key)
                    ? null
                    : ($"TABLE {shown}", "the project has no table of that name");

            case "Index":
                return model.Indexes.ContainsKey(key) || IsKeyOrExclusionIndex(model, node)
                    ? null
                    : ($"INDEX {shown}", "the project has no index of that name");

            case "Column" when node.ColumnName is not null:
                var statement = $"COLUMN {shown}.{SqlIdentifiers.KeyPart(node.ColumnName)}";
                if (model.Tables.TryGetValue(key, out var table))
                {
                    return HasColumn(table, node.ColumnName) || ColumnsMayBeElsewhere(model, table)
                        ? null
                        : (statement, $"table {shown} has no column {SqlIdentifiers.KeyPart(node.ColumnName)}");
                }

                // A view's, a materialized view's, or a composite type's column may be commented on too.
                return model.Views.ContainsKey(key) || model.Types.ContainsKey(key)
                    ? null
                    : (statement, $"the project has no table, view, or composite type {shown}");

            default:
                return null;
        }
    }

    private static bool HasColumn(TableDefinition table, string name)
        => table.Columns.Any(column => string.Equals(column.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Whether the table takes columns from somewhere this check does not look: a parent or a partitioned table (whose columns a later pass adds, and whose
    /// comments <see cref="InheritedColumnDefaultPass"/> checks), or a <c>LIKE</c> source the project does not declare as a table or a composite type.
    /// </summary>
    private static bool ColumnsMayBeElsewhere(DatabaseModel model, TableDefinition table)
        => table.InheritsFrom.Count > 0
            || !string.IsNullOrWhiteSpace(table.PartitionOfTableName)
            || table.LikeClauses.Any(like => DatabaseModel.CreateKey(like.SchemaName, like.Name) is var source
                && !model.Tables.ContainsKey(source)
                && !model.Types.ContainsKey(source));

    /// <summary>The index of a primary key, unique, or exclusion constraint, which has the constraint's name and is not an index of the model's own (G-295).</summary>
    private static bool IsKeyOrExclusionIndex(DatabaseModel model, ObjectCommentNode node)
        => model.Constraints.Values.Any(constraint =>
            string.Equals(constraint.Name, node.TableName, StringComparison.Ordinal)
            && string.Equals(constraint.SchemaName, node.SchemaName, StringComparison.Ordinal)
            && constraint.ConstraintType?.Trim().ToUpperInvariant() is { } type
            && (type.Contains("PRIMARY", StringComparison.Ordinal) || type.Contains("UNIQUE", StringComparison.Ordinal) || type.Contains("EXCLU", StringComparison.Ordinal)));
}

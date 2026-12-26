using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// A partition's CHECK constraints against those of the table it is a partition of (G-491), checked once the model's expressions have their comparison forms. PostgreSQL
/// refuses to attach a partition that lacks one of its parent's (<c>child table is missing constraint "k"</c>), and any partition that has one of that name with another
/// expression, <c>NO INHERIT</c>, or <c>NOT ENFORCED</c> where the parent's is enforced. A CHECK the parent gets by <c>ALTER TABLE</c> PostgreSQL also adds to the
/// partitions attached before it; the project's files have no order between them, so such a one is not required, as for a NOT NULL (G-477).
/// </summary>
internal sealed class PartitionCheckConstraintPass
{
    public void Execute(DatabaseModel model)
    {
        // Stryker disable once statement : the pass is internal and SemanticPipeline, its only caller, never passes null
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        var checks = model.Constraints.Values
            .Where(static constraint => constraint.DeclarationNode is { CheckExpressionAst: not null, TableName: not null })
            .ToLookup(static constraint => DatabaseModel.CreateKey(constraint.SchemaName, constraint.TableName!), SqlIdentifiers.NameComparer);

        foreach (var table in model.Tables.Values.OrderBy(static table => table.Key, StringComparer.Ordinal))
        {
            if (table.DeclarationNode is not TableNode node)
            {
                continue;
            }

            // A partition made with PARTITION OF, which lists no columns, has its parent's CHECKs; one made as a table of its own has only those it states, or copies with
            // LIKE, which may be from something the project does not declare.
            var isAttached = node.Columns.Count > 0
                && node.LikeClauses.All(like => model.Tables.ContainsKey(DatabaseModel.CreateKey(like.SchemaName, like.Name)));
            var seen = new HashSet<string>(SqlIdentifiers.NameComparer) { table.Key };
            for (var child = table; ParentOf(model, child) is { } parent && seen.Add(parent.Key); child = parent)
            {
                foreach (var check in checks[parent.Key].OrderBy(static check => check.Name, StringComparer.Ordinal))
                {
                    var copy = node.InheritedChecks
                        .Concat(checks[table.Key].Select(static own => own.DeclarationNode!))
                        .FirstOrDefault(candidate => string.Equals(candidate.Name, check.Name, StringComparison.Ordinal));
                    if (Problem(model, table, isAttached, check, copy) is { } problem)
                    {
                        diagnostics.Add(SemanticDiagnostics.Error(
                            $"Partition {DatabaseModel.ShownKey(table.Key)} of {DatabaseModel.ShownKey(parent.Key)}: {problem}.",
                            table.Location,
                            nameof(PartitionCheckConstraintPass)));
                    }
                }
            }
        }
    }

    private static string? Problem(DatabaseModel model, TableDefinition table, bool isAttached, ConstraintDefinition parentCheck, ConstraintNode? copy)
    {
        var name = SqlIdentifiers.KeyPart(parentCheck.Name);
        if (copy is null)
        {
            return isAttached && parentCheck.DeclarationNode!.IsDeclaredInCreateTable
                ? $"it lacks CHECK constraint {name} ({parentCheck.DeclarationNode.RawCheckExpression}); a table that is attached must have all its parent's CHECK constraints"
                : null;
        }

        if (copy.IsNoInherit)
        {
            return $"CHECK constraint {name} is NO INHERIT, but the parent's is not";
        }

        if (!copy.IsEnforced && parentCheck.DeclarationNode!.IsEnforced)
        {
            return $"CHECK constraint {name} is NOT ENFORCED, but the parent's is enforced";
        }

        var expression = SemanticDiffNormalizationPass.NormalizeTreeExpression(
            model, table.SchemaName, table.Name, OwnTableQualifiers.StripTree(copy.CheckExpressionAst, copy.SchemaName, copy.TableName));
        return string.Equals(expression, parentCheck.NormalizedCheckExpression, StringComparison.Ordinal)
            ? null
            : $"CHECK constraint {name} is ({copy.RawCheckExpression}), but the parent's is ({parentCheck.DeclarationNode!.RawCheckExpression})";
    }

    private static TableDefinition? ParentOf(DatabaseModel model, TableDefinition table)
        => string.IsNullOrWhiteSpace(table.PartitionOfTableName)
            ? null
            : model.Tables.GetValueOrDefault(DatabaseModel.CreateKey(table.PartitionOfSchemaName, table.PartitionOfTableName));
}

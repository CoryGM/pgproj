using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Reads <c>CREATE SCHEMA</c> (G-284) and <c>COMMENT ON SCHEMA</c> (G-160) statements into <see cref="DatabaseModel.SchemaDefinitions"/>. It runs after every file is declared,
/// so a comment may be in a different file from the <c>CREATE SCHEMA</c> (or from every object in the schema); when a schema is commented more than once the last statement
/// wins, as it does in the database.
/// </summary>
internal static class SchemaCommentDeclarations
{
    public static void Declare(IEnumerable<SqlSyntaxTree> trees, DatabaseModel model)
    {
        if (model.SchemaDefinitions is not IDictionary<string, SchemaDefinition> schemas)
        {
            // Stryker disable once String : the declaration pass always passes a model backed by mutable collections, so this is never thrown (unreached)
            throw new InvalidOperationException($"{nameof(DatabaseModel)}.{nameof(DatabaseModel.SchemaDefinitions)} must be backed by a mutable dictionary during declaration.");
        }

        // Stryker disable once NullCoalescing : copying the trees to an array reads the same trees
        var treeList = trees as IReadOnlyCollection<SqlSyntaxTree> ?? trees.ToArray();
        foreach (var node in treeList.SelectMany(static tree => tree.Schemas))
        {
            if (string.IsNullOrEmpty(node.Name))
            // Stryker disable once Block : as the statement inside it: a CREATE SCHEMA always names its schema (unreached)
            {
                // Stryker disable once Statement : a CREATE SCHEMA always names its schema (unreached)
                continue;
            }

            var key = SchemaKeys.Create(node.Name);
            schemas[key] = schemas.TryGetValue(key, out var declared)
                ?
                    // Stryker disable once Boolean : every schema already here came from an earlier CREATE SCHEMA, so it is declared already
                    declared with { IsDeclared = true }
                : new SchemaDefinition(key, node.Name) { DeclarationNode = node, IsDeclared = true };
        }

        foreach (var tree in treeList)
        {
            foreach (var node in tree.ObjectComments.Where(static node => node.ObjectKind == "Schema"))
            {
                var name = node.TableName;
                if (string.IsNullOrEmpty(name))
                // Stryker disable once Block : as the statement inside it: a COMMENT ON SCHEMA always names its schema (unreached)
                {
                    // Stryker disable once Statement : a COMMENT ON SCHEMA always names its schema (unreached)
                    continue;
                }

                var key = SchemaKeys.Create(name);
                schemas[key] = (schemas.TryGetValue(key, out var existing) ? existing : new SchemaDefinition(key, name) { DeclarationNode = node }) with
                {
                    // PostgreSQL stores an empty comment as none.
                    // Stryker disable once Conditional : the parser already gives an empty comment as null
                    Comment = string.IsNullOrEmpty(node.CommentText) ? null : node.CommentText,
                    IsCommentStated = true,
                };
            }
        }
    }
}

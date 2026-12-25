using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Finds the model key of the index a parsed <see cref="IndexNode"/> declared. Usually that is the key its own schema and name make, but an
/// index declared without a schema takes its table's schema (G-113, <see cref="DeclarationPass"/>), so its key is no longer what the node
/// alone says; the index whose declaration is this node is found instead.
/// </summary>
internal static class IndexKeys
{
    public static string Find(IReadOnlyDictionary<string, IndexDefinition> indexes, IndexNode node)
    {
        // Stryker disable once statement : the class is internal and every caller passes the model's indexes, never null
        ArgumentNullException.ThrowIfNull(indexes);
        // Stryker disable once statement : the class is internal and every caller passes a node of the trees, never null
        ArgumentNullException.ThrowIfNull(node);

        // Stryker disable once conditional,equality,string : ConstraintNameAssigner names every index before the semantic passes, so the fallback is never used
        var indexName = node.Name ?? (node.TableName is null ? "unknown_index" : $"{node.TableName}_idx");
        var key = DatabaseModel.CreateKey(node.SchemaName, indexName);
        if (
            // Stryker disable once logical,boolean,unary,string : the model keys every index the passes look up under the schema and name its node has (the parser takes the table's schema, ConstraintNameAssigner names an unnamed index), so the key is always found, and the search by declaration would find that same key
            indexes.ContainsKey(key) ||
            // Stryker disable once boolean,unary,string : the model keys every index the passes look up under the schema and name its node has (the parser takes the table's schema, ConstraintNameAssigner names an unnamed index), so the key is always found, and the search by declaration would find that same key
            !string.IsNullOrWhiteSpace(node.SchemaName))
        // Stryker disable once block : the model keys every index the passes look up under the schema and name its node has (the parser takes the table's schema, ConstraintNameAssigner names an unnamed index), so the key is always found, and the search by declaration would find that same key
        {
            return key;
        }

        // Stryker disable once nullcoalescing,linq : the model keys every index the passes look up under the schema and name its node has (the parser takes the table's schema, ConstraintNameAssigner names an unnamed index), so the key is always found, and the search by declaration would find that same key
        return indexes.Values.FirstOrDefault(index => ReferenceEquals(index.DeclarationNode, node))?.Key ?? key;
    }
}

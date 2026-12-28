using Hkmast.Parser;

namespace Hkmast.Semantics;

public sealed class SemanticBuilder
{
    private readonly SemanticPipeline _pipeline = new();

    public DatabaseModel Build(
        IEnumerable<SqlSyntaxTree> syntaxTrees,
        IReadOnlyList<string>? schemas = null,
        bool excludeGrants = false,
        bool excludeRoleMemberships = false,
        IReadOnlyList<string>? searchPath = null,
        bool excludeOwners = false,
        IReadOnlyList<SqlSyntaxTree>? likeSourceTrees = null)
    {
        // Stryker disable once Statement : SemanticPipeline.Execute throws the same ArgumentNullException for the same parameter
        ArgumentNullException.ThrowIfNull(syntaxTrees);
        return _pipeline.Execute(syntaxTrees, schemas, excludeGrants, excludeRoleMemberships, searchPath, excludeOwners, likeSourceTrees);
    }
}

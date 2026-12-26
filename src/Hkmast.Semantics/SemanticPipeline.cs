using Hkmast.Parser;

namespace Hkmast.Semantics;

public sealed class SemanticPipeline
{
    private readonly DeclarationPass _declarationPass = new();
    private readonly ColumnPass _columnPass = new();
    private readonly PartitionColumnInheritancePass _partitionColumnInheritancePass = new();
    private readonly TableInheritancePass _tableInheritancePass = new();
    private readonly ForeignTableCheckPass _foreignTableCheckPass = new();
    private readonly PublicationRowFilterCheckPass _publicationRowFilterCheckPass = new();
    private readonly PublicationReplicaIdentityCheckPass _publicationReplicaIdentityCheckPass = new();
    private readonly PartitionIndexCheckPass _partitionIndexCheckPass = new();
    private readonly PartitionCheckConstraintPass _partitionCheckConstraintPass = new();
    private readonly InheritedColumnDefaultPass _inheritedColumnDefaultPass = new();
    private readonly ConstraintPass _constraintPass = new();
    private readonly ExpressionMappingPass _expressionMappingPass = new();
    private readonly DeepDependencyPass _deepDependencyPass = new();
    private readonly DeepColumnDefaultPass _deepColumnDefaultPass = new();
    private readonly DeepIndexExpressionPass _deepIndexExpressionPass = new();
    private readonly DeepTypeStructurePass _deepTypeStructurePass = new();
    private readonly DeepConstraintMappingPass _deepConstraintMappingPass = new();
    private readonly QueryBodyBindingPass _queryBodyBindingPass = new();
    private readonly PlpgsqlBodyReferencePass _plpgsqlBodyReferencePass = new();
    private readonly SearchPathValidationPass _searchPathValidationPass = new();
    private readonly ExpressionNormalizationPass _expressionNormalizationPass = new();
    private readonly ExpressionSemanticBindingPass _expressionSemanticBindingPass = new();
    private readonly ProcedureIdentityPass _procedureIdentityPass = new();
    private readonly SemanticDiffNormalizationPass _semanticDiffNormalizationPass = new();
    private readonly DependencyPass _dependencyPass = new();
    private readonly CollationSourcePass _collationSourcePass = new();
    private readonly SemanticBinder _semanticBinder = new();
    private readonly TypeResolutionPass _typeResolutionPass = new();
    private readonly FunctionSignatureValidationPass _functionSignatureValidationPass = new();
    private readonly SemanticCyclePass _semanticCyclePass = new();
    private readonly SemanticGraphPass _semanticGraphPass = new();
    private readonly SemanticCycleExplanationPass _semanticCycleExplanationPass = new();
    private readonly ValidationPass _validationPass = new();
    private readonly ErrorRecoveryPass _errorRecoveryPass = new();

    public DatabaseModel Execute(
        IEnumerable<SqlSyntaxTree> syntaxTrees,
        IReadOnlyList<string>? schemas = null,
        bool excludeGrants = false,
        bool excludeRoleMemberships = false,
        IReadOnlyList<string>? searchPath = null,
        bool excludeOwners = false,
        IReadOnlyList<SqlSyntaxTree>? likeSourceTrees = null)
    {
        ArgumentNullException.ThrowIfNull(syntaxTrees);
        // Stryker disable once NullCoalescing : copying the trees to an array reads the same trees
        var trees = syntaxTrees as IReadOnlyList<SqlSyntaxTree> ?? syntaxTrees.ToArray();

        // The passes walk expression trees recursively, so they run on a large stack (G-272).
        return LargeStack.Run(() => ExecuteOnLargeStack(trees, schemas, excludeGrants, excludeRoleMemberships, searchPath, excludeOwners, likeSourceTrees));
    }

    private DatabaseModel ExecuteOnLargeStack(
        IReadOnlyList<SqlSyntaxTree> syntaxTrees,
        IReadOnlyList<string>? schemas,
        bool excludeGrants,
        bool excludeRoleMemberships,
        IReadOnlyList<string>? searchPath,
        bool excludeOwners,
        IReadOnlyList<SqlSyntaxTree>? likeSourceTrees)
    {

        var model = DatabaseModel.Empty;
        model.Schemas = schemas ?? [];
        model.SearchPath = searchPath is { Count: > 0 } ? searchPath : ["public"];

        // A tenant template's files carry their own path, its first schema the one they were read for (G-290); every object in that schema resolves
        // its unqualified names along it.
        model.SchemaSearchPaths = syntaxTrees
            .Where(static tree => tree.SearchPath is { Count: > 0 })
            .GroupBy(static tree => tree.SearchPath![0], Hkmast.Parser.SqlIdentifiers.NameComparer)
            .ToDictionary(
                static group => group.Key,
                // Stryker disable once Linq : a group from GroupBy always has an element, so First and FirstOrDefault agree
                static group => group.First().SearchPath!,
                Hkmast.Parser.SqlIdentifiers.NameComparer);

        // An unqualified reference (a table an index or ALTER TABLE names, a type, a trigger's function) takes the schema the search path
        // finds it in, before ALTER TABLE columns join their tables (G-47) and before anything is keyed (G-93). Then unnamed constraints
        // receive PostgreSQL's default names across all files.
        // A typed table is given the columns of its composite type before its columns are read or an ALTER TABLE joins them (G-136).
        // A base type is not modeled, and the functions it names are left out with it (G-241).
        var qualifiedTrees = BaseTypeApplier.Apply(SearchPathQualifier.Apply(syntaxTrees, model.SearchPath, model.SchemaSearchPaths));
        // Stryker disable once NullCoalescing : copying the trees to an array reads the same trees
        var (expandedTrees, typedTableProblems) = TypedTableExpansion.Apply(qualifiedTrees as IReadOnlyList<SqlSyntaxTree> ?? qualifiedTrees.ToArray());
        // A table written with LIKE is given what it copies before an ALTER TABLE can name a copied column (G-221); a source the project does not declare
        // is read from likeSourceTrees, which diff and publish read from the database.
        var (likeTrees, externalLikeSources) = TableLikeExpander.Apply(expandedTrees, likeSourceTrees);
        model.ExternalLikeSources = externalLikeSources;
        // A column named with its own table (CHECK (t.a > 0)) is read without it, as PostgreSQL stores it (G-457), once every expression is on its table.
        var trees = OwnTableQualifiers.Apply(ConstraintNameAssigner.Assign(AlterPublicationApplier.Apply(AlterDomainCheckApplier.Apply(AlterTableColumnApplier.Apply(likeTrees)))));

        _declarationPass.Execute(model, trees, excludeGrants, excludeRoleMemberships, excludeOwners);
        if (typedTableProblems.Count > 0)
        {
            model.Diagnostics = [.. model.Diagnostics, .. typedTableProblems.Select(static problem => SemanticDiagnostics.Error(problem.Message, problem.Location, nameof(TypedTableExpansion)))];
        }

        model = _columnPass.Execute(model, trees);
        model = _partitionColumnInheritancePass.Execute(model);
        model = _tableInheritancePass.Execute(model);
        model = _inheritedColumnDefaultPass.Execute(model, trees);
        model = _constraintPass.Execute(model, trees);
        model = CommentTargetCheck.Apply(model, trees);
        model = _collationSourcePass.Execute(model);
        model = _dependencyPass.Execute(model, trees);
        model = _validationPass.Execute(model);
        model = _expressionMappingPass.Execute(model);
        model = _deepDependencyPass.Execute(model);
        model = _deepColumnDefaultPass.Execute(model, trees);
        model = _deepIndexExpressionPass.Execute(model, trees);
        model = _deepTypeStructurePass.Execute(model, trees);
        model = _deepConstraintMappingPass.Execute(model, trees);
        model = _queryBodyBindingPass.Execute(model, trees);
        model = _typeResolutionPass.Execute(model);
        model = _semanticBinder.Execute(model);
        model = _expressionNormalizationPass.Execute(model);
        model = _expressionSemanticBindingPass.Execute(model);
        model = _searchPathValidationPass.Execute(model, trees);
        model = _plpgsqlBodyReferencePass.Execute(model, trees);
        model = _procedureIdentityPass.Execute(model);
        _semanticDiffNormalizationPass.Execute(model);
        _functionSignatureValidationPass.Execute(model);
        // What PostgreSQL refuses on a foreign table (G-133), reported here.
        _foreignTableCheckPass.Execute(model);
        // What PostgreSQL refuses in a publication's row filter (G-398), reported here.
        _publicationRowFilterCheckPass.Execute(model);
        // A row filter on a column outside the replica identity (G-402), reported here.
        _publicationReplicaIdentityCheckPass.Execute(model);
        // What PostgreSQL refuses in a partition index attached to its parent's, and a partial attach (G-414), reported here.
        _partitionIndexCheckPass.Execute(model);
        // A partition without its parent's CHECK, or with another one of its name (G-491), reported here.
        _partitionCheckConstraintPass.Execute(model);
        _semanticCyclePass.Execute(model);
        _semanticGraphPass.Execute(model);
        _semanticCycleExplanationPass.Execute(model);
        _errorRecoveryPass.Execute(model);

        return model;
    }
}

namespace Hkmast.Semantics;

/// <summary>
/// What a set of expression trees names, for ordering (G-370): the functions they call and the types they cast to, as written, and the keys of the
/// project operators they use. Read from pg_query's trees with <see cref="ExpressionAstReader"/>, so a word inside a string literal is no name. It is
/// for the dependency graph only: it binds nothing onto the model and reports nothing, so a name that is no project object simply adds no edge.
/// </summary>
public static class ExpressionReferences
{
    /// <summary>The names found in the trees.</summary>
    public sealed record Names(IReadOnlyList<string> Functions, IReadOnlyList<string> Types, IReadOnlyList<string> OperatorKeys)
    {
        /// <summary>The relations a subquery reads (<c>OfQueries</c>); empty from <c>Of</c>.</summary>
        public IReadOnlyList<string> Relations { get; init; } = [];
    }

    /// <summary>The functions, types, and project operators <paramref name="trees"/> name; an operator is resolved from <paramref name="contextSchema"/>.</summary>
    public static Names Of(DatabaseModel model, string? contextSchema, IEnumerable<string?> trees)
        => Of(model, contextSchema, trees, OperandScope.None);

    /// <summary>
    /// <see cref="Of(DatabaseModel, string?, IEnumerable{string?})"/>, with an operator matched by its operands' types where they are known (G-407):
    /// <paramref name="scope"/> says what the trees' names stand for (a table's columns, a domain's <c>VALUE</c>).
    /// </summary>
    public static Names Of(DatabaseModel model, string? contextSchema, IEnumerable<string?> trees, OperandScope scope)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(trees);
        ArgumentNullException.ThrowIfNull(scope);

        var functions = new List<string>();
        var types = new List<string>();
        var operators = new List<OperatorUse>();
        foreach (var tree in trees)
        {
            if (string.IsNullOrWhiteSpace(tree))
            {
                // Stryker disable once statement : ExpressionAstReader reads nothing from a blank tree either
                continue;
            }

            var references = ExpressionAstReader.Collect(tree);
            functions.AddRange(references.Functions);
            types.AddRange(references.Types);
            operators.AddRange(references.OperatorUses);
        }

        return new Names(functions, types, operators.Count == 0 ? [] : OperatorReferences.Resolve(model, operators, contextSchema, scope));
    }

    /// <summary>
    /// What the trees name, their subqueries included (<c>EXISTS (SELECT 1 FROM app.t WHERE app.f(x))</c>), for an expression that may hold one, such as a
    /// policy's (G-371): <c>Of</c> does not look inside a subquery, which a <c>CHECK</c> or an index cannot have. <see cref="Names.Relations"/> are the
    /// relations read, as written (<c>schema.name</c>, or the name alone); a <c>WITH</c> name is not a relation.
    /// </summary>
    public static Names OfQueries(DatabaseModel model, string? contextSchema, IEnumerable<string?> trees)
        => OfQueries(model, contextSchema, trees, OperandScope.None);

    /// <summary><see cref="OfQueries(DatabaseModel, string?, IEnumerable{string?})"/>, with an operator matched by its operands' types where they are known (G-407).</summary>
    public static Names OfQueries(DatabaseModel model, string? contextSchema, IEnumerable<string?> trees, OperandScope scope)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(trees);
        ArgumentNullException.ThrowIfNull(scope);

        var functions = new List<string>();
        var types = new List<string>();
        var operators = new List<OperatorUse>();
        var relations = new List<string>();
        foreach (var tree in trees)
        {
            if (string.IsNullOrWhiteSpace(tree))
            {
                // Stryker disable once statement : QueryAstReader reads nothing from a blank tree either
                continue;
            }

            var references = QueryAstReader.Collect(tree);
            functions.AddRange(references.Functions);
            types.AddRange(references.Types);
            operators.AddRange(references.OperatorUses);
            relations.AddRange(references.Relations.Select(static relation => relation.SchemaName is null ? relation.Name : DatabaseModel.CreateKey(relation.SchemaName, relation.Name)));
        }

        return new Names(functions, types, operators.Count == 0 ? [] : OperatorReferences.Resolve(model, operators, contextSchema, scope)) { Relations = relations };
    }

    /// <summary>The keys of the project operators named <paramref name="names"/> (<c>===</c> or <c>app.===</c>), every overload (G-373): a name alone says nothing of the operands.</summary>
    public static IReadOnlyList<string> Operators(DatabaseModel model, string? contextSchema, IEnumerable<string> names)
    {
        // Stryker disable once statement : OperatorReferences.Resolve refuses a null model with the same exception and parameter name
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(names);

        return OperatorReferences.Resolve(model, names, contextSchema);
    }
}

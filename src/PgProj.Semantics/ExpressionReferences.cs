namespace PgProj.Semantics;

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
        /// <summary>The relations a subquery reads (<see cref="OfQueries"/>); empty from <see cref="Of"/>.</summary>
        public IReadOnlyList<string> Relations { get; init; } = [];
    }

    /// <summary>The functions, types, and project operators <paramref name="trees"/> name; an operator is resolved from <paramref name="contextSchema"/>.</summary>
    public static Names Of(DatabaseModel model, string? contextSchema, IEnumerable<string?> trees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(trees);

        var functions = new List<string>();
        var types = new List<string>();
        var operators = new List<string>();
        foreach (var tree in trees)
        {
            if (string.IsNullOrWhiteSpace(tree))
            {
                continue;
            }

            var references = ExpressionAstReader.Collect(tree);
            functions.AddRange(references.Functions);
            types.AddRange(references.Types);
            operators.AddRange(references.Operators);
        }

        return new Names(functions, types, operators.Count == 0 ? [] : OperatorReferences.Resolve(model, operators, contextSchema));
    }

    /// <summary>
    /// What the trees name, their subqueries included (<c>EXISTS (SELECT 1 FROM app.t WHERE app.f(x))</c>), for an expression that may hold one, such as a
    /// policy's (G-371): <see cref="Of"/> does not look inside a subquery, which a <c>CHECK</c> or an index cannot have. <see cref="Names.Relations"/> are the
    /// relations read, as written (<c>schema.name</c>, or the name alone); a <c>WITH</c> name is not a relation.
    /// </summary>
    public static Names OfQueries(DatabaseModel model, string? contextSchema, IEnumerable<string?> trees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(trees);

        var functions = new List<string>();
        var types = new List<string>();
        var operators = new List<string>();
        var relations = new List<string>();
        foreach (var tree in trees)
        {
            if (string.IsNullOrWhiteSpace(tree))
            {
                continue;
            }

            var references = QueryAstReader.Collect(tree);
            functions.AddRange(references.Functions);
            types.AddRange(references.Types);
            operators.AddRange(references.Operators);
            relations.AddRange(references.Relations.Select(static relation => relation.SchemaName is null ? relation.Name : DatabaseModel.CreateKey(relation.SchemaName, relation.Name)));
        }

        return new Names(functions, types, operators.Count == 0 ? [] : OperatorReferences.Resolve(model, operators, contextSchema)) { Relations = relations };
    }

    /// <summary>The keys of the project operators named <paramref name="names"/> (<c>===</c> or <c>app.===</c>), every overload, as an expression's are found (G-373).</summary>
    public static IReadOnlyList<string> Operators(DatabaseModel model, string? contextSchema, IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(names);

        return OperatorReferences.Resolve(model, names, contextSchema);
    }
}

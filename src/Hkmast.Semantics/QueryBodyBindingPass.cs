using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Binds what a view's query and a SQL-language routine body read, from pg_query's tree for them (<see cref="QueryAstReader"/>), onto
/// the view or routine: the tables, views, and columns it reads, the functions it calls, and the types it casts to (G-90). It replaced
/// <c>DeepCteAndSubqueryPass</c>, which found the same things with regular expressions over the SQL text.
/// <para>
/// A relation resolves to a project table, else a project view (<see cref="ViewDefinition.ReferencedViews"/>, so a view over a view is
/// created after it, G-91), else it is kept as written in <c>ReferencedTables</c> for <see cref="SemanticBinder"/> to report as missing.
/// A column is bound only when its qualifier names a project table; a column of a view, a CTE, or a subquery is not checked. Names
/// resolve as PostgreSQL resolves them: a qualified name in its schema, an unqualified one along the search path (G-93).
/// This pass reports nothing itself: every missing reference it keeps is reported once, by <see cref="SemanticBinder"/>.
/// </para>
/// </summary>
internal sealed class QueryBodyBindingPass
{
    public DatabaseModel Execute(DatabaseModel model, IEnumerable<SqlSyntaxTree> syntaxTrees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(syntaxTrees);

        var views = new Dictionary<string, ViewDefinition>(model.Views, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var functions = new Dictionary<string, FunctionDefinition>(model.Functions, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var procedures = new Dictionary<string, ProcedureDefinition>(model.Procedures, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var rules = new Dictionary<string, RuleDefinition>(model.Rules, Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var syntaxTree in syntaxTrees)
        {
            foreach (var node in syntaxTree.Nodes)
            {
                // A view written as an element of CREATE SCHEMA s finds its names in s first (G-415).
                using var resolving = SchemaElementSearchPath.ResolvingNamesOf(node);
                switch (node)
                {
                    // Stryker disable once string : a view always has a name, so the stand-in is never used
                    case ViewNode { QueryAst: { } queryAst } viewNode
                        when views.TryGetValue(DatabaseModel.CreateKey(viewNode.SchemaName, viewNode.Name ?? "unknown_view"), out var view):
                    {
                        var bound = Bind(model, view.SchemaName, QueryAstReader.Collect(queryAst), OperandScope.None);
                        views[view.Key] = view with
                        {
                            ReferencedTables = Merge(view.ReferencedTables, bound.Tables),
                            ReferencedViews = Merge(view.ReferencedViews, bound.Views.Where(key => !string.Equals(key, view.Key, StringComparison.Ordinal))),
                            ReferencedColumns = Merge(view.ReferencedColumns, bound.Columns),
                            ReferencedTypes = Merge(view.ReferencedTypes, bound.Types),
                            ReferencedFunctions = Merge(view.ReferencedFunctions, bound.Functions),
                            ReferencedOperators = OperatorReferences.Merge(view.ReferencedOperators, bound.Operators),
                        };
                        break;
                    }

                    // Stryker disable once string : a function always has a name, so the stand-in is never used
                    case FunctionNode { BodyAst: { } bodyAst } functionNode
                        when functions.TryGetValue(
                            DatabaseModel.CreateRoutineKey(functionNode.SchemaName, functionNode.Name ?? "unknown_function", functionNode.Signature?.RenderArgumentTypeSignature()),
                            out var function):
                    {
                        var bound = Bind(model, function.SchemaName, QueryAstReader.Collect(bodyAst), OperandScope.ForRoutine(function.Signature));
                        functions[function.Key] = function with
                        {
                            ReferencedTables = Merge(function.ReferencedTables, bound.Tables),
                            ReferencedViews = Merge(function.ReferencedViews, bound.Views),
                            ReferencedColumns = Merge(function.ReferencedColumns, bound.Columns),
                            ReferencedTypes = Merge(function.ReferencedTypes, bound.Types),
                            ReferencedFunctions = Merge(function.ReferencedFunctions, bound.Functions),
                            ReferencedOperators = OperatorReferences.Merge(function.ReferencedOperators, bound.Operators),
                        };
                        break;
                    }

                    // Stryker disable once string : a rule always has a name, so the stand-in is never used
                    case RuleNode { QueryAst: { } ruleAst } ruleNode
                        when rules.TryGetValue(RuleKeys.Create(ruleNode.SchemaName, ruleNode.TableName, ruleNode.Name ?? "unknown_rule"), out var rule):
                    {
                        // A rule is created after the relation it is on (a table or a view) and after everything its condition and actions use.
                        // Stryker disable once string : a rule is always on a relation, so its table name is never null
                        var target = new QueryAstReader.Relation(rule.SchemaName, rule.TableName ?? string.Empty);
                        // NEW and OLD are rows of the relation the rule is on.
                        var bound = Bind(model, rule.SchemaName, QueryAstReader.Collect(ruleAst), OperandScope.ForTable(Resolve(model.Tables.Values, target, rule.SchemaName, model.SearchPathFor(rule.SchemaName))));
                        var targetTables = new List<string>();
                        var targetViews = new List<string>();
                        if (Resolve(model.Tables.Values, target, rule.SchemaName, model.SearchPathFor(rule.SchemaName)) is { } targetTable)
                        {
                            targetTables.Add(targetTable.Key);
                        }
                        else if (Resolve(model.Views.Values, target, rule.SchemaName, model.SearchPathFor(rule.SchemaName)) is { } targetView)
                        {
                            targetViews.Add(targetView.Key);
                        }
                        else
                        {
                            targetTables.Add(Written(target));
                        }

                        rules[rule.Key] = rule with
                        {
                            ReferencedTables = Merge(rule.ReferencedTables, bound.Tables.Concat(targetTables)),
                            ReferencedViews = Merge(rule.ReferencedViews, bound.Views.Concat(targetViews)),
                            ReferencedColumns = Merge(rule.ReferencedColumns, bound.Columns),
                            ReferencedTypes = Merge(rule.ReferencedTypes, bound.Types),
                            ReferencedFunctions = Merge(rule.ReferencedFunctions, bound.Functions),
                            ReferencedOperators = OperatorReferences.Merge(rule.ReferencedOperators, bound.Operators),
                        };
                        break;
                    }

                    // Stryker disable once string : a procedure always has a name, so the stand-in is never used
                    case ProcedureNode { BodyAst: { } bodyAst } procedureNode
                        when procedures.TryGetValue(
                            DatabaseModel.CreateRoutineKey(procedureNode.SchemaName, procedureNode.Name ?? "unknown_procedure", procedureNode.Signature?.RenderArgumentTypeSignature()),
                            out var procedure):
                    {
                        var bound = Bind(model, procedure.SchemaName, QueryAstReader.Collect(bodyAst), OperandScope.ForRoutine(procedure.Signature, numbersParameters: procedure.Signature?.HasOutParameter != true));
                        procedures[procedure.Key] = procedure with
                        {
                            ReferencedTables = Merge(procedure.ReferencedTables, bound.Tables),
                            ReferencedViews = Merge(procedure.ReferencedViews, bound.Views),
                            ReferencedColumns = Merge(procedure.ReferencedColumns, bound.Columns),
                            ReferencedTypes = Merge(procedure.ReferencedTypes, bound.Types),
                            ReferencedFunctions = Merge(procedure.ReferencedFunctions, bound.Functions),
                            ReferencedOperators = OperatorReferences.Merge(procedure.ReferencedOperators, bound.Operators),
                        };
                        break;
                    }
                }
            }
        }

        return model with
        {
            Views = views,
            Functions = functions,
            Procedures = procedures,
            Rules = rules,
            Aggregates = model.Aggregates.ToDictionary(static pair => pair.Key, pair => pair.Value with { ReferencedOperators = SortOperator(model, pair.Value) }, Hkmast.Parser.SqlIdentifiers.NameComparer),
        };
    }

    /// <summary>
    /// An aggregate's sort operator: PostgreSQL looks it up with the aggregate's argument type on both sides (G-407), so it is matched by that type when the
    /// aggregate has one argument.
    /// </summary>
    private static IReadOnlyList<string> SortOperator(DatabaseModel model, AggregateDefinition aggregate)
    {
        if (!aggregate.Options.TryGetValue("sortop", out var sortOperator))
        {
            return [];
        }

        var use = aggregate.Arguments is [{ Length: > 0 } argument]
            ? new OperatorUse(sortOperator, true, new OperatorOperand { TypeName = RoutineTypeNames.Canonicalize(argument) }, new OperatorOperand { TypeName = RoutineTypeNames.Canonicalize(argument) })
            : OperatorUse.NameOnly(sortOperator);
        return OperatorReferences.Resolve(model, [use], aggregate.SchemaName, OperandScope.None);
    }

    private sealed record Bound(
        IReadOnlyList<string> Tables,
        IReadOnlyList<string> Views,
        IReadOnlyList<string> Columns,
        IReadOnlyList<string> Functions,
        IReadOnlyList<string> Types,
        IReadOnlyList<string> Operators);

    private static Bound Bind(DatabaseModel model, string? ownerSchema, QueryAstReader.References references, OperandScope scope)
    {
        var tables = new List<string>();
        var views = new List<string>();
        foreach (var relation in references.Relations)
        {
            if (IsBuiltIn(relation))
            {
                continue;
            }

            var onPath = FirstOnPath(model, relation, ownerSchema);
            if (onPath is TableDefinition or SequenceDefinition)
            {
                // A sequence is read as a table is (SELECT last_value FROM seq, G-231).
                tables.Add(onPath.Key);
            }
            else if (onPath is not null)
            {
                views.Add(onPath.Key);
            }
            else if (Resolve(model.Tables.Values, relation, ownerSchema, model.SearchPathFor(ownerSchema)) is { } table)
            {
                tables.Add(table.Key);
            }
            else if (Resolve(model.Views.Values, relation, ownerSchema, model.SearchPathFor(ownerSchema)) is { } view)
            {
                views.Add(view.Key);
            }
            else
            {
                tables.Add(Written(relation));
            }
        }

        var columns = new List<string>();
        foreach (var column in references.Columns)
        {
            var table = IsBuiltIn(column.Relation) ? null
                : FirstOnPath(model, column.Relation, ownerSchema) is { } onPath ? onPath as TableDefinition
                : Resolve(model.Tables.Values, column.Relation, ownerSchema, model.SearchPathFor(ownerSchema));
            if (table is null)
            {
                // A view's, a CTE's, or a subquery's column; or a relation that is itself missing, which is reported as such.
                continue;
            }

            var match = table.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, column.Name, StringComparison.Ordinal));
            columns.Add(match?.Key ?? $"{column.Qualifier}.{column.Name}");
        }

        return new Bound(tables, views, columns, references.Functions, references.Types, OperatorReferences.Resolve(model, references.OperatorUses, ownerSchema, scope));
    }

    /// <summary>
    /// What an unqualified relation name is (G-493): tables, views, and sequences share their names in PostgreSQL, so the first schema of the search path that has any of
    /// them decides, whatever a later one has. Null for a qualified name, and for one that is not on the path.
    /// </summary>
    private static ISemanticNode? FirstOnPath(DatabaseModel model, QueryAstReader.Relation relation, string? ownerSchema)
        => relation.SchemaName is not null
            ? null
            : model.SearchPathFor(ownerSchema)
                .Select(schema => DatabaseModel.CreateKey(schema, relation.Name))
                .Select(key => (ISemanticNode?)model.Tables.GetValueOrDefault(key) ?? (ISemanticNode?)model.Views.GetValueOrDefault(key) ?? model.Sequences.GetValueOrDefault(key))
                .FirstOrDefault(static node => node is not null);

    internal static TNode? Resolve<TNode>(IEnumerable<TNode> candidates, QueryAstReader.Relation relation, string? ownerSchema, IReadOnlyList<string> searchPath)
        where TNode : class, ISemanticNode
    {
        // Stryker disable once nullcoalescing : a copy of the candidates holds the same nodes in the same order
        var list = candidates as IReadOnlyCollection<TNode> ?? candidates.ToArray();
        if (relation.SchemaName is not null)
        {
            return list.FirstOrDefault(node => Named(node, relation.SchemaName, relation.Name));
        }

        // The first schema of the search path that has it, as PostgreSQL finds it (G-93); then, for a reference SearchPathValidationPass
        // reports as off the path, the owner's schema and then any, so it still binds.
        return searchPath.Select(schema => list.FirstOrDefault(node => Named(node, schema, relation.Name))).FirstOrDefault(static node => node is not null)
            ?? list.FirstOrDefault(node => Named(node, ownerSchema, relation.Name))
            ?? list.FirstOrDefault(node => string.Equals(node.Name, relation.Name, StringComparison.Ordinal));
    }

    private static bool Named(ISemanticNode node, string? schemaName, string name)
        => string.Equals(node.SchemaName, schemaName, StringComparison.Ordinal)
            && string.Equals(node.Name, name, StringComparison.Ordinal);

    internal static bool IsBuiltIn(QueryAstReader.Relation relation)
        // Stryker disable once nullcoalescing,string : with no schema, no stand-in is a built-in schema; and a qualified name is tested by its schema again in IsBuiltInRelation
        => PostgreSqlSystemReferences.IsBuiltInSchema(relation.SchemaName ?? string.Empty)
            || PostgreSqlSystemReferences.IsBuiltInRelation(Written(relation));

    internal static string Written(QueryAstReader.Relation relation)
        => relation.SchemaName is null ? relation.Name : $"{relation.SchemaName}.{relation.Name}";

    private static IReadOnlyList<string> Merge(IEnumerable<string> current, IEnumerable<string> additional)
        => current
            .Concat(additional)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
            .ToArray();
}

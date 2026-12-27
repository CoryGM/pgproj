using Hkmast.Semantics;

namespace Hkmast.Dependencies;

public sealed class DependencyAnalyzer
{
    public DependencyGraph Analyze(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        return AnalyzeCore([model]);
    }

    /// <summary>The relation names of <paramref name="model"/> (G-414): its tables, views, sequences, indexes, and the indexes of its keys.</summary>
    private static HashSet<(string Schema, string Name)> RelationNames(DatabaseModel model)
    {
        static (string, string) Name(string? schema, string name) => (schema ?? "public", name);
        return model.Tables.Values.Select(static table => Name(table.SchemaName, table.Name))
            .Concat(model.Views.Values.Select(static view => Name(view.SchemaName, view.Name)))
            .Concat(model.Sequences.Values.Select(static sequence => Name(sequence.SchemaName, sequence.Name)))
            .Concat(model.Indexes.Values.Select(static index => Name(index.SchemaName, index.Name)))
            .Concat(model.Constraints.Values
                .Where(static constraint => constraint.ConstraintType is { } type && (type.Contains("PRIMARY", StringComparison.OrdinalIgnoreCase) || type.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) || type.Contains("EXCLU", StringComparison.OrdinalIgnoreCase)))
                .Select(static constraint => Name(constraint.SchemaName, constraint.Name)))
            .ToHashSet();
    }

    /// <summary>
    /// Builds a single dependency graph covering the union of nodes from both the current
    /// (old/live) and desired (new/source) models. A node present in both models keeps the
    /// dependencies extracted from the new model (its future definition); a node present only
    /// in the old model (i.e. a removed object) keeps the dependencies extracted from the old
    /// model. This lets callers order removed objects dependent-first (via a reversed
    /// <see cref="DependencyGraph.TopologicalSort"/>) alongside added/modified objects, instead
    /// of falling back to an unordered drop pass (G-27).
    /// </summary>
    public DependencyGraph Analyze(DatabaseModel oldModel, DatabaseModel newModel)
    {
        ArgumentNullException.ThrowIfNull(oldModel);
        ArgumentNullException.ThrowIfNull(newModel);

        var graph = AnalyzeCore([newModel, oldModel]);
        graph.TargetNodeIds = newModel.GetAllNodes().Select(static node => node.Key).ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);
        graph.ReplacedUnmodeledPrivileges = oldModel.UnmodeledPrivileges;
        graph.ReplacedDependencies = oldModel.LiveDependencies;
        graph.ReplacedTables = oldModel.Tables;
        graph.ReplacedIndexes = oldModel.Indexes;
        graph.ReplacedRelationNames = RelationNames(oldModel);
        graph.ReplacedOwners = oldModel.LiveOwners;
        graph.ReplacedConnectedRole = oldModel.ConnectedRole;
        graph.ReplacedComments = oldModel.Constraints.Values
            .Where(static constraint => constraint.Comment is not null)
            .Select(static constraint => (Key: DependencyGraph.CommentKey(constraint), Comment: constraint.Comment!))
            .Concat(oldModel.Triggers.Values
                .Where(static trigger => trigger.Comment is not null)
                .Select(static trigger => (Key: DependencyGraph.CommentKey(trigger), Comment: trigger.Comment!)))
            .Concat(oldModel.Policies.Values
                .Where(static policy => policy.Comment is not null)
                .Select(static policy => (Key: DependencyGraph.CommentKey(policy), Comment: policy.Comment!)))
            .ToDictionary(static entry => entry.Key, static entry => entry.Comment, Hkmast.Parser.SqlIdentifiers.NameComparer);
        AddRetiredDependencies(graph, oldModel, newModel);
        return graph;
    }

    /// <summary>
    /// For every object present in both models, records the dependencies its old definition had and its new one does not
    /// (G-52). The merged graph keeps only the new definition's dependencies, so a removed object that a surviving object is
    /// still using in the live database would otherwise look free to drop.
    /// </summary>
    private static void AddRetiredDependencies(DependencyGraph graph, DatabaseModel oldModel, DatabaseModel newModel)
    {
        var newNodesByKey = new Dictionary<string, ISemanticNode>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var node in newModel.GetAllNodes())
        {
            newNodesByKey.TryAdd(node.Key, node);
        }

        var oldExtensionIds = ExtensionIds(oldModel);
        var newExtensionIds = ExtensionIds(newModel);

        foreach (var oldNode in oldModel.GetAllNodes())
        {
            if (!newNodesByKey.TryGetValue(oldNode.Key, out var newNode))
            {
                continue;
            }

            // Every object depends on every extension (G-46), so an extension the new model no longer has is retired by all.
            var oldDependencies = ExtractDependencies(oldModel, oldNode).Concat(oldExtensionIds.Where(id => !string.Equals(id, oldNode.Key, StringComparison.Ordinal)));
            var newDependencies = ExtractDependencies(newModel, newNode)
                .Concat(newExtensionIds.Where(id => !string.Equals(id, newNode.Key, StringComparison.Ordinal)))
                .ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);

            foreach (var dependencyId in oldDependencies.Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer))
            {
                if (!newDependencies.Contains(dependencyId)
                    && !string.Equals(dependencyId, oldNode.Key, StringComparison.Ordinal)
                    && graph.Nodes.ContainsKey(oldNode.Key)
                    && graph.Nodes.ContainsKey(dependencyId))
                {
                    graph.AddRetiredDependency(oldNode.Key, dependencyId);
                }
            }
        }
    }

    private static string[] ExtensionIds(DatabaseModel model)
        => model.Types.Values
            .Where(static type => string.Equals(type.TypeKind, "extension", StringComparison.OrdinalIgnoreCase))
            .Select(static type => type.Key)
            .ToArray();

    private static DependencyGraph AnalyzeCore(IReadOnlyList<DatabaseModel> models)
    {
        var graph = new DependencyGraph();
        var referencedNodeIdsByNode = new Dictionary<string, IReadOnlyList<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var model in models)
        {
            foreach (var semanticNode in model.GetAllNodes())
            {
                if (referencedNodeIdsByNode.ContainsKey(semanticNode.Key))
                {
                    continue;
                }

                var referencedNodeIds = ExtractDependencies(model, semanticNode);
                referencedNodeIdsByNode[semanticNode.Key] = referencedNodeIds;
                graph.AddNode(DependencyNode.FromSemanticNode(semanticNode, referencedNodeIds));
            }
        }

        // Extensions install the types, functions, and operators other objects use, and a function an extension
        // provides is not a node the graph can point at (for example DEFAULT uuid_generate_v4()). So every other
        // object depends on every extension: extensions are created first and dropped last (G-46).
        var extensionIds = models
            .SelectMany(static model => model.Types.Values)
            .Where(static type => string.Equals(type.TypeKind, "extension", StringComparison.OrdinalIgnoreCase))
            .Select(static type => type.Key)
            .Where(referencedNodeIdsByNode.ContainsKey)
            .ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);

        // An extension is created after the ones it requires and dropped before them (G-213): in a project those declared before it, in a live
        // database the ones it requires. Each model's view is added, so a create follows the project's order and a drop the database's.
        foreach (var extension in models.SelectMany(static model => model.Types.Values).Where(type => extensionIds.Contains(type.Key)))
        {
            referencedNodeIdsByNode[extension.Key] = referencedNodeIdsByNode[extension.Key]
                .Concat(extension.ExtensionRequires.Where(required => extensionIds.Contains(required) && !string.Equals(required, extension.Key, StringComparison.Ordinal)))
                .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
                .ToArray();
        }

        if (extensionIds.Count > 0)
        {
            foreach (var nodeId in referencedNodeIdsByNode.Keys.Where(nodeId => !extensionIds.Contains(nodeId)).ToArray())
            {
                referencedNodeIdsByNode[nodeId] = referencedNodeIdsByNode[nodeId]
                    .Concat(extensionIds)
                    .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
                    .ToArray();
            }
        }

        foreach (var (nodeId, referencedNodeIds) in referencedNodeIdsByNode)
        {
            foreach (var referencedNodeId in referencedNodeIds)
            {
                if (graph.Nodes.ContainsKey(referencedNodeId))
                {
                    graph.AddEdge(nodeId, referencedNodeId);
                }
            }
        }

        AddCastUseEdges(models, graph);

        var cycles = graph.DetectCycles();
        var split = new Dictionary<string, List<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var splitDefaults = new Dictionary<string, List<SplitDefault>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        while (cycles.Count > 0 && (TryBreakViewCycle(graph, cycles[0], split) || TryBreakDefaultCycle(models, graph, cycles[0], splitDefaults)))
        {
            cycles = graph.DetectCycles();
        }

        if (cycles.Count > 0)
        {
            throw new GraphCycleException(cycles[0]);
        }

        graph.SplitViews = split.ToDictionary(static pair => pair.Key, static pair => (IReadOnlyList<string>)pair.Value, Hkmast.Parser.SqlIdentifiers.NameComparer);
        graph.SplitDefaults = splitDefaults.ToDictionary(static pair => pair.Key, static pair => (IReadOnlyList<SplitDefault>)pair.Value, Hkmast.Parser.SqlIdentifiers.NameComparer);
        return graph;
    }

    /// <summary>
    /// An object that casts to a type (<c>id::app.mood</c>) is created after every project cast to that type, and so after the cast's function, and dropped
    /// before it (G-372): PostgreSQL looks the cast up when the object is created. Which cast an expression uses depends on the type of what is cast, which
    /// hkmast does not infer, so the edge goes to every cast whose target is the type named, a project type or a built-in one (<c>::int</c>). The casts read are
    /// those in a clause (<see cref="ClauseTrees"/>), a routine parameter's <c>DEFAULT</c>, and a view's, rule's or SQL routine's query. An edge that would close a
    /// cycle is not added: the cast's own function may cast to its type too.
    /// </summary>
    private static void AddCastUseEdges(IReadOnlyList<DatabaseModel> models, DependencyGraph graph)
    {
        foreach (var model in models)
        {
            var castsByTarget = new Dictionary<string, List<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
            foreach (var cast in model.Casts.Values.Where(cast => graph.Nodes.ContainsKey(cast.Key)))
            {
                if (CastTypeIdentity(model, null, cast.TargetType) is { } target)
                {
                    (castsByTarget.TryGetValue(target, out var keys) ? keys : castsByTarget[target] = []).Add(cast.Key);
                }
            }

            if (castsByTarget.Count == 0)
            {
                continue;
            }

            foreach (var node in model.GetAllNodes())
            {
                if (node is CastDefinition || !graph.Nodes.ContainsKey(node.Key))
                {
                    continue;
                }

                using var resolving = SchemaElementSearchPath.ResolvingNamesOf(node);
                var targets = CastTypesNamed(model, node)
                    .Select(type => CastTypeIdentity(model, node.SchemaName, type))
                    .OfType<string>()
                    .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
                    .ToArray();
                foreach (var target in targets)
                {
                    if (!castsByTarget.TryGetValue(target, out var castKeys))
                    {
                        continue;
                    }

                    foreach (var castKey in castKeys.Where(castKey => !Reaches(graph, castKey, node.Key)))
                    {
                        graph.AddEdge(node.Key, castKey);
                    }
                }
            }
        }
    }

    private static IEnumerable<string> CastTypesNamed(DatabaseModel model, ISemanticNode node)
    {
        var trees = ClauseTrees(node)
            .Concat(node switch
            {
                FunctionDefinition function => ParameterDefaultTrees(function.Signature),
                ProcedureDefinition procedure => ParameterDefaultTrees(procedure.Signature),
                _ => [],
            })
            .Where(static tree => !string.IsNullOrWhiteSpace(tree))
            .ToArray();
        var named = trees.Length == 0
            ? []
            : node is PolicyDefinition ? ExpressionReferences.OfQueries(model, node.SchemaName, trees).Types : ExpressionReferences.Of(model, node.SchemaName, trees).Types;

        // A query body's types are the ones QueryBodyBindingPass read from its tree: its casts, and a JSON_TABLE column's or a function's signature types,
        // which only add an edge that is not needed.
        var bodies = node switch
        {
            ViewDefinition view => view.ReferencedTypes,
            FunctionDefinition function => function.ReferencedTypes,
            ProcedureDefinition procedure => procedure.ReferencedTypes,
            RuleDefinition rule => rule.ReferencedTypes,
            _ => [],
        };
        return named.Concat(bodies);
    }

    private static IEnumerable<string?> ParameterDefaultTrees(Hkmast.Parser.RoutineSignature? signature)
        => signature?.Parameters.Select(static parameter => parameter.DefaultExpressionAst) ?? [];

    /// <summary>A type as a cast is matched: the project type's key, found along the search path, or else the built-in type's comparison form (<c>int4</c>).</summary>
    private static string? CastTypeIdentity(DatabaseModel model, string? schemaName, string? type)
    {
        if (string.IsNullOrWhiteSpace(type))
        {
            return null;
        }

        string? found = null;
        AddAlongPath(model, schemaName, type.Trim(), (schema, name) =>
        {
            if (found is null && TryResolveTypeKey(model, schema, name, out var key))
            {
                found = key;
            }

            return found is not null;
        });
        return found ?? CastTypeNames.Canonicalize(type);
    }

    private static bool Reaches(DependencyGraph graph, string fromNodeId, string toNodeId)
    {
        var seen = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer) { fromNodeId };
        var pending = new Stack<string>([fromNodeId]);
        while (pending.Count > 0)
        {
            foreach (var dependency in graph.GetDependencies(pending.Pop()))
            {
                if (string.Equals(dependency.NodeId, toNodeId, StringComparison.Ordinal))
                {
                    return true;
                }

                if (seen.Add(dependency.NodeId))
                {
                    pending.Push(dependency.NodeId);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// A cycle of views, which <c>CREATE OR REPLACE VIEW</c> makes possible (G-254), is broken at a view the project replaced: it is created from its first definition, which does not refer to the
    /// others, and replaced by its real body once they exist. The edges from that view to the other views of the cycle are taken out of the graph and kept in <paramref name="split"/>.
    /// </summary>
    private static bool TryBreakViewCycle(DependencyGraph graph, IReadOnlyList<string> cycle, Dictionary<string, List<string>> split)
    {
        var members = cycle.Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer).ToArray();
        if (!members.All(member => graph.Nodes.TryGetValue(member, out var node) && node.SemanticNode is ViewDefinition))
        {
            return false;
        }

        var breaker = members
            .Where(member => graph.Nodes[member].SemanticNode is ViewDefinition { InitialDefinition: not null, IsMaterialized: false })
            .OrderBy(static member => member, StringComparer.Ordinal)
            .FirstOrDefault();
        if (breaker is null)
        {
            return false;
        }

        var removed = split.TryGetValue(breaker, out var existing) ? existing : split[breaker] = [];
        var progressed = false;
        foreach (var member in members.Where(member => !string.Equals(member, breaker, StringComparison.Ordinal)))
        {
            if (graph.RemoveEdge(breaker, member))
            {
                removed.Add(member);
                progressed = true;
            }
        }

        return progressed;
    }

    /// <summary>
    /// A cycle through a column default (G-484), <c>a int DEFAULT f()</c> where f reads the table, is broken at the default: the edge from the table to the function is
    /// taken out, and the default kept in <paramref name="split"/> to be set once the function exists. A column added to a table the database has is the exception:
    /// set later, its default would not reach the rows already there, so what reads the table is created first instead, unless it names the new column.
    /// </summary>
    private static bool TryBreakDefaultCycle(IReadOnlyList<DatabaseModel> models, DependencyGraph graph, IReadOnlyList<string> cycle, Dictionary<string, List<SplitDefault>> split)
    {
        // The last node of a cycle is its first again.
        for (var i = 0; i < cycle.Count - 1; i++)
        {
            var (tableId, functionId) = (cycle[i], cycle[i + 1]);
            // The graph holds the definition of the first model that has the object.
            if (graph.Nodes[tableId].SemanticNode is not TableDefinition table || models.FirstOrDefault(model => model.Tables.ContainsKey(tableId)) is not { } model)
            {
                continue;
            }

            var defaults = DeferrableDefaults.Of(model, table).Where(call => Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(call.FunctionKey, functionId)).ToArray();
            if (defaults.Length == 0)
            {
                continue;
            }

            var reader = cycle[i == 0 ? cycle.Count - 2 : i - 1];
            var live = models.Skip(1).Select(old => old.Tables.GetValueOrDefault(tableId)).FirstOrDefault();
            if (live is not null && !ReferenceEquals(live, table))
            {
                var added = table.Columns
                    .Where(column => !live.Columns.Any(old => Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(old.Name, column.Name)
                        || Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(old.Name, column.RenamedFrom ?? column.Name)))
                    .Select(static column => column.Name)
                    .ToArray();
                if (defaults.Any(call => added.Contains(call.Column, Hkmast.Parser.SqlIdentifiers.NameComparer))
                    && ReadsWithout(graph.Nodes[reader].SemanticNode, added)
                    && graph.RemoveEdge(reader, tableId))
                {
                    return true;
                }
            }

            if (!graph.RemoveEdge(tableId, functionId))
            {
                continue;
            }

            if (!split.TryGetValue(tableId, out var kept))
            {
                split[tableId] = kept = [];
            }

            kept.AddRange(defaults.Select(static call => new SplitDefault(call.Column, call.FunctionKey)));
            return true;
        }

        return false;
    }

    /// <summary>Whether a function or view can be created before <paramref name="columns"/> are added: its text names none of them, and takes no <c>*</c> but <c>count(*)</c>.</summary>
    private static bool ReadsWithout(ISemanticNode reader, IReadOnlyList<string> columns)
    {
        var text = reader switch
        {
            FunctionDefinition function => function.RawBody,
            ViewDefinition view => view.RawBodyExpression,
            _ => null,
        };

        return !string.IsNullOrWhiteSpace(text)
            && !AllColumnsRegex.IsMatch(text)
            && !columns.Any(column => System.Text.RegularExpressions.Regex.IsMatch(
                text,
                $@"(?<![\w$]){System.Text.RegularExpressions.Regex.Escape(column)}(?![\w$])",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1)));
    }

    private static readonly System.Text.RegularExpressions.Regex AllColumnsRegex = new(
        @"(\b(SELECT|ALL|DISTINCT|RETURNING)|[.,])\s*\*",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    private static IReadOnlyList<string> ExtractDependencies(DatabaseModel model, ISemanticNode semanticNode)
    {
        ArgumentNullException.ThrowIfNull(semanticNode);

        var dependencyIds = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        // An object written as an element of CREATE SCHEMA s finds the names it writes in s first, as PostgreSQL does (G-415).
        using var resolving = SchemaElementSearchPath.ResolvingNamesOf(semanticNode);
        switch (semanticNode)
        {
            case TableDefinition table:
                AddTypeDependencies(model, table.SchemaName, table.ReferencedTypes, dependencyIds);

                foreach (var column in table.Columns)
                {
                    if (!string.IsNullOrWhiteSpace(column.DataType))
                    {
                        AddTypeDependency(model, table.SchemaName, column.DataType, dependencyIds);
                    }
                }

                AddOwnedSequenceDependencies(model, table, dependencyIds);
                AddIdentityNameDependencies(model, table, dependencyIds);
                AddDefaultSequenceDependencies(model, table, dependencyIds);

                // Column DEFAULT/GENERATED expressions may reference other tables (e.g. via a
                // function call that queries another table) or functions; DeepDependencyPass
                // already populates these on the table, so consume them here (G-08).
                AddTableDependencies(model, table.SchemaName, table.ReferencedTables, dependencyIds);
                AddFunctionDependencies(model, table.SchemaName, table.ReferencedFunctions, dependencyIds);

                // A foreign table after its server (G-133).
                if (table.ForeignServer is { } foreignServer && model.ForeignServers.ContainsKey(ForeignDataKeys.Server(foreignServer)))
                {
                    dependencyIds.Add(ForeignDataKeys.Server(foreignServer));
                }
                AddOperatorDependencies(model, table.Columns.SelectMany(static column => column.ReferencedOperators), dependencyIds);
                AddCollationDependencies(model, table.SchemaName, table.Columns.Select(static column => column.CollationName), dependencyIds);
                // A partition key's COLLATE is resolved when the table is created too (G-353).
                AddCollationDependencies(model, table.SchemaName, table.PartitionKeyElements.Select(static element => element.CollationName), dependencyIds);
                AddLikeDependencies(model, table, dependencyIds);

                // A partition key expression is resolved when the table is created, so the functions it calls come first (G-248).
                foreach (var element in table.PartitionKeyElements)
                {
                    AddCalledFunctionDependencies(model, table.SchemaName, element.RawExpression, dependencyIds);
                }

                break;

            case ViewDefinition view:
                AddTableDependencies(model, view.SchemaName, view.ReferencedTables, dependencyIds);
                // The types the body names (a cast, a JSON_TABLE column) must exist when the view is created (G-231).
                AddTypeDependencies(model, view.SchemaName, view.ReferencedTypes, dependencyIds);
                AddPrimaryKeyDependencies(model, view, dependencyIds);
                AddFunctionDependencies(model, view.SchemaName, view.ReferencedFunctions, dependencyIds);
                AddOperatorDependencies(model, view.ReferencedOperators, dependencyIds);
                // TODO: Add deeper view dependency extraction from parsed query expressions.
                break;

            case FunctionDefinition function:
                AddTypeDependencies(model, function.SchemaName, function.ReferencedTypes, dependencyIds);
                AddFunctionDependencies(model, function.SchemaName, function.ReferencedFunctions, dependencyIds);
                AddOperatorDependencies(model, function.ReferencedOperators, dependencyIds);

                // A SQL-language body's tables, calls, and casts are read from its tree by QueryBodyBindingPass (G-90);
                // consume them here (G-08).
                AddTableDependencies(model, function.SchemaName, function.ReferencedTables, dependencyIds);
                AddBodySequenceDependencies(model, function.SchemaName, function.Language, function.RawBody, dependencyIds);
                AddDeclaredVariableDependencies(model, function.SchemaName, function.Language, function.RawBody, dependencyIds);
                AddParameterDefaultDependencies(model, function.SchemaName, function.Signature, dependencyIds);

                // A base type's support function is created before the type, which needs it, while a shell stands in for the type (G-267): the type and its
                // functions refer to each other, and the edge from the function is the one that goes.
                foreach (var baseType in BaseTypesSupportedBy(model, function))
                {
                    dependencyIds.Remove(baseType.Key);
                }

                // TODO: Add deeper function dependency extraction for argument types.
                break;

            // A server after its wrapper: the project's own, or the extension that installs it (postgres_fdw); a user mapping after its server (G-132).
            case ForeignServerDefinition server:
                if (model.ForeignDataWrappers.ContainsKey(ForeignDataKeys.Wrapper(server.Wrapper)))
                {
                    dependencyIds.Add(ForeignDataKeys.Wrapper(server.Wrapper));
                }
                else if (model.Types.ContainsKey(ExtensionKeys.Create(server.Wrapper)))
                {
                    dependencyIds.Add(ExtensionKeys.Create(server.Wrapper));
                }

                break;

            case UserMappingDefinition mapping:
                dependencyIds.Add(ForeignDataKeys.Server(mapping.Server));
                break;

            case ProcedureDefinition procedure:
                // A SQL-language body's tables, calls, casts, and operators are read from its tree by QueryBodyBindingPass, as a function's are; PostgreSQL resolves
                // them when the procedure is created (G-371).
                AddTableDependencies(model, procedure.SchemaName, procedure.ReferencedTables, dependencyIds);
                AddTypeDependencies(model, procedure.SchemaName, procedure.ReferencedTypes, dependencyIds);
                AddFunctionDependencies(model, procedure.SchemaName, procedure.ReferencedFunctions, dependencyIds);
                AddOperatorDependencies(model, procedure.ReferencedOperators, dependencyIds);
                AddBodySequenceDependencies(model, procedure.SchemaName, procedure.Language, procedure.RawBody, dependencyIds);
                AddDeclaredVariableDependencies(model, procedure.SchemaName, procedure.Language, procedure.RawBody, dependencyIds);
                AddCalledProcedureDependencies(model, procedure, dependencyIds);
                AddParameterDefaultDependencies(model, procedure.SchemaName, procedure.Signature, dependencyIds);
                break;

            case IndexDefinition index:
                AddTableDependency(model, index.SchemaName, index.TableName, dependencyIds);

                // An index on a materialized view is created after the view (G-171).
                if (model.FindMaterializedView(index.SchemaName, index.TableName) is { } indexedView)
                {
                    dependencyIds.Add(indexedView.Key);
                }

                AddTableDependencies(model, index.SchemaName, index.ReferencedTables, dependencyIds);
                AddPartitionIndexDependencies(model, index, dependencyIds);

                // Partial-index predicates may call functions; DeepDependencyPass already
                // populates this on the index, so consume it here (G-08).
                AddFunctionDependencies(model, index.SchemaName, index.ReferencedFunctions, dependencyIds);
                AddOperatorDependencies(model, index.ReferencedOperators, dependencyIds);
                AddCollationDependencies(model, index.SchemaName, index.KeyElements.Select(static element => element.CollationName), dependencyIds);

                // The collations an expression key or predicate names are added below for every kind (G-353).
                // TODO: Add index dependency extraction for operator classes.
                break;

            case ConstraintDefinition constraint:
                AddTableDependency(model, constraint.SchemaName, constraint.TableName, dependencyIds);
                AddTableDependencies(model, constraint.SchemaName, constraint.ReferencedTables, dependencyIds);

                // CHECK expressions may call functions; DeepDependencyPass already populates
                // this on the constraint, so consume it here (G-08). Foreign key targets are
                // already covered by ReferencedTables above.
                AddFunctionDependencies(model, constraint.SchemaName, constraint.ReferencedFunctions, dependencyIds);
                AddOperatorDependencies(model, constraint.ReferencedOperators, dependencyIds);
                // An exclusion element's COLLATE names a collation as an index key's does (G-354).
                AddCollationDependencies(model, constraint.SchemaName, constraint.ExclusionElements.Select(static element => element.CollationName), dependencyIds);

                // A foreign key also needs the PRIMARY KEY/UNIQUE constraint (or unique index) it
                // references to exist first: constraints deploy as separate ALTER TABLE statements,
                // and PostgreSQL rejects the foreign key otherwise (G-41).
                AddReferencedKeyDependencies(model, constraint, dependencyIds);
                AddInheritedMergeDependencies(model, constraint, dependencyIds);
                AddForeignKeyNumberOrderDependencies(model, constraint, dependencyIds);
                break;

            case TypeDefinition type:
                AddTypeDependencies(model, type.SchemaName, type.ReferencedTypes, dependencyIds);
                AddFunctionDependencies(model, type.SchemaName, type.ReferencedFunctions, dependencyIds);
                AddOperatorDependencies(model, type.ReferencedOperators, dependencyIds);
                AddCollationDependencies(model, type.SchemaName, type.CompositeFields.Select(static field => field.CollationName).Append(type.RangeOptions?.CollationName).Append(type.DomainCollationName), dependencyIds);

                // A domain's default is evaluated when a value is inserted, but PostgreSQL resolves what it names when the domain is created (G-231).
                AddSequencesNamedIn(model, type.SchemaName, type.DomainRawDefaultExpression, dependencyIds);
                AddCalledFunctionDependencies(model, type.SchemaName, type.DomainRawDefaultExpression, dependencyIds);
                break;

            case CollationDefinition { FromName: { } fromName } collation:
                // A collation made FROM one of the project's is created after it (G-397); a built-in source adds nothing.
                AddCollationDependencies(model, collation.SchemaName, [fromName], dependencyIds);
                break;

            case GrantDefinition grant:
                AddGrantedObjectDependencies(model, grant, dependencyIds);
                break;

            case TextSearchConfigurationDefinition configuration:
                // A configuration is created after the dictionaries its mappings name and the configuration it copies (G-149); a built-in one is not the project's.
                foreach (var name in configuration.NormalizedMappings.Values.SelectMany(static names => names).Append(configuration.NormalizedCopyFrom ?? string.Empty))
                {
                    // The mappings name them as schema.name; their keys carry their kind (G-228).
                    if (model.TextSearchDictionaries.TryGetValue("tsdictionary:" + name, out var dictionary))
                    {
                        dependencyIds.Add(dictionary.Key);
                    }
                    else if (model.TextSearchConfigurations.TryGetValue("tsconfiguration:" + name, out var copied))
                    {
                        dependencyIds.Add(copied.Key);
                    }
                }

                break;

            case CastDefinition cast:
                // A cast has no schema of its own: an unqualified type (CREATE CAST (integer AS xint4), as init writes one) is found along the project's
                // search path, as PostgreSQL finds it when the cast is created. Without the edge to its type, the edges to the cast from what casts to the
                // type (AddCastUseEdges) could put the cast before the type it names: a base type's support functions name the type too (G-372).
                foreach (var type in cast.ReferencedTypes)
                {
                    AddAlongPath(model, null, type, (schema, name) =>
                    {
                        var before = dependencyIds.Count;
                        AddTypeDependency(model, schema, name, dependencyIds);
                        return dependencyIds.Count > before;
                    });
                }

                AddFunctionDependencies(model, null, cast.ReferencedFunctions, dependencyIds);
                break;

            case OwnerDefinition owner:
                // The owner is set after the object exists (G-146). A schema is not a node of the graph, so its edge is simply not added.
                dependencyIds.Add(owner.ObjectKey);
                break;

            default:
                AddTableDependencies(model, semanticNode.SchemaName, semanticNode.ReferencedTables, dependencyIds);
                AddTypeDependencies(model, semanticNode.SchemaName, semanticNode.ReferencedTypes, dependencyIds);
                AddFunctionDependencies(model, semanticNode.SchemaName, semanticNode.ReferencedFunctions, dependencyIds);
                AddOperatorDependencies(model, semanticNode.ReferencedOperators, dependencyIds);
                break;
        }

        AddClauseDependencies(model, semanticNode, dependencyIds);
        AddTextSearchConfigurationDependencies(model, semanticNode, dependencyIds);
        AddExpressionSequenceDependencies(model, semanticNode, dependencyIds);
        AddDefaultPrivilegeDependencies(model, semanticNode, dependencyIds);

        // A collation named inside an expression (an index key's, a predicate's, a CHECK's, a default's, a view's query) is resolved when the object is
        // created, so a project collation comes first and is dropped after it (G-353).
        AddCollationDependencies(model, semanticNode.SchemaName, ExpressionCollations.Of(semanticNode), dependencyIds);

        // A view, or a SQL-language routine body, that reads another view needs that view first; PostgreSQL resolves both at CREATE (G-90, G-91).
        var referencedViews = semanticNode switch
        {
            ViewDefinition view => view.ReferencedViews,
            FunctionDefinition function => function.ReferencedViews,
            ProcedureDefinition procedure => procedure.ReferencedViews,
            RuleDefinition rule => rule.ReferencedViews,
            _ => [],
        };
        foreach (var viewKey in referencedViews)
        {
            if (model.TryGetView(viewKey, out var view) && view is not null)
            {
                dependencyIds.Add(view.Key);
            }
        }

        // An operator's own function (PROCEDURE, RESTRICT, JOIN) is created before the operator, which needs it, so it never depends on that operator (G-407):
        // a use in its body that was matched to it (by name, or by operand types that could reach it) is one PostgreSQL resolves to another operator, or one
        // it could not create the function with anyway. The edge from the function is the one that goes, as for a base type's support function.
        if (semanticNode is FunctionDefinition supportCandidate)
        {
            foreach (var operatorKey in OperatorsSupportedBy(model, supportCandidate, dependencyIds))
            {
                dependencyIds.Remove(operatorKey);
            }
        }

        dependencyIds.Remove(semanticNode.Key);
        return dependencyIds.ToArray();
    }

    /// <summary>The operators among <paramref name="dependencyIds"/> that run <paramref name="function"/> or estimate with it (G-407).</summary>
    private static IReadOnlyList<string> OperatorsSupportedBy(DatabaseModel model, FunctionDefinition function, IEnumerable<string> dependencyIds)
    {
        var supported = new List<string>();
        foreach (var key in dependencyIds)
        {
            if (!model.Operators.TryGetValue(key, out var definition))
            {
                continue;
            }

            // The operator's functions found as its own edges are (AddFunctionDependencies), so the two always agree.
            var functions = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
            AddFunctionDependencies(model, definition.SchemaName, definition.ReferencedFunctions, functions);
            if (functions.Contains(function.Key))
            {
                supported.Add(key);
            }
        }

        return supported;
    }

    /// <summary>
    /// <c>GRANT ... ON ALL TABLES|SEQUENCES|FUNCTIONS IN SCHEMA s</c> applies to the objects that exist when it runs, so it depends
    /// on every object of that kind in the schema: it is emitted after they are created, and revoked before they are dropped
    /// (G-61). Without the edges its position depended on the order the model enumerated objects in, and a sequence created in
    /// the same publish came after the grant and was never granted anything. Other grants (on the schema itself, or default
    /// privileges, which apply to objects created later) name no existing object and get no edges.
    /// </summary>
    /// <summary>The default-privilege rules of each model, by the kind of object they cover (G-339), read once per model.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DatabaseModel, ILookup<string, GrantDefinition>> DefaultPrivilegeRules = new();

    /// <summary>
    /// An object a default-privilege rule covers (<c>ALTER DEFAULT PRIVILEGES [IN SCHEMA s] GRANT ... ON TABLES|SEQUENCES|FUNCTIONS|TYPES</c>, global or in the
    /// object's schema) is created after the rule (G-339, the user's decision of 2026-11-09), so it gets what the rule gives, as running the project's SQL on an
    /// empty database would. A rule applies only to what is created after it.
    /// </summary>
    private static void AddDefaultPrivilegeDependencies(DatabaseModel model, ISemanticNode semanticNode, ISet<string> dependencyIds)
    {
        var kind = semanticNode switch
        {
            TableDefinition or ViewDefinition => "tables",
            SequenceDefinition => "sequences",
            FunctionDefinition or ProcedureDefinition or AggregateDefinition => "functions",
            TypeDefinition type when !string.Equals(type.TypeKind, "extension", StringComparison.OrdinalIgnoreCase) => "types",
            _ => null,
        };
        if (kind is null)
        {
            return;
        }

        var rules = DefaultPrivilegeRules.GetValue(model, static rulesModel => rulesModel.Grants.Values
            .Where(static grant => grant.ObjectKey?.StartsWith("default ", StringComparison.Ordinal) == true)
            .ToLookup(static grant => GrantExpansion.DefaultPrivilegeKind(grant.ObjectKey!), StringComparer.Ordinal));
        foreach (var rule in rules[kind])
        {
            if (rule.SchemaName is null || string.Equals(rule.SchemaName, semanticNode.SchemaName, StringComparison.Ordinal))
            {
                dependencyIds.Add(rule.Key);
            }
        }
    }

    /// <summary>The base types of <paramref name="model"/> that name <paramref name="function"/> as one of their support functions (G-267).</summary>
    public static IEnumerable<TypeDefinition> BaseTypesSupportedBy(DatabaseModel model, FunctionDefinition function)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(function);

        var name = Hkmast.Parser.SqlIdentifiers.JoinKey(function.SchemaName ?? "public", function.Name);
        return model.Types.Values.Where(type => type.BaseTypeOptions?.Functions.Values.Contains(name, StringComparer.Ordinal) == true);
    }

    private static void AddGrantedObjectDependencies(DatabaseModel model, GrantDefinition grant, ISet<string> dependencyIds)
    {
        AddGrantedObjectDependenciesCore(model, grant, dependencyIds);

        // A grant on an object comes after the object's owner is set: changing an owner moves the old owner's privileges to the new one, so a grant issued
        // before it could be moved with them (G-146).
        if (dependencyIds.Count > 0)
        {
            foreach (var owner in model.Owners.Values.Where(owner => dependencyIds.Contains(owner.ObjectKey)).ToArray())
            {
                dependencyIds.Add(owner.Key);
            }
        }
    }

    private static void AddGrantedObjectDependenciesCore(DatabaseModel model, GrantDefinition grant, ISet<string> dependencyIds)
    {
        var objectKey = grant.ObjectKey ?? string.Empty;
        bool InSchema(string? schemaName) => string.Equals(schemaName, grant.SchemaName, StringComparison.Ordinal);

        if (objectKey.StartsWith("all tables in schema:", StringComparison.OrdinalIgnoreCase))
        {
            // ALL TABLES covers tables, views, and materialized views alike.
            foreach (var table in model.Tables.Values.Where(table => InSchema(table.SchemaName)))
            {
                dependencyIds.Add(table.Key);
            }

            foreach (var view in model.Views.Values.Where(view => InSchema(view.SchemaName)))
            {
                dependencyIds.Add(view.Key);
            }
        }
        else if (objectKey.StartsWith("all sequences in schema:", StringComparison.OrdinalIgnoreCase))
        {
            foreach (var sequence in model.Sequences.Values.Where(sequence => InSchema(sequence.SchemaName)))
            {
                dependencyIds.Add(sequence.Key);
            }
        }
        else if (objectKey.StartsWith("all functions in schema:", StringComparison.OrdinalIgnoreCase)
            || objectKey.StartsWith("all procedures in schema:", StringComparison.OrdinalIgnoreCase)
            || objectKey.StartsWith("all routines in schema:", StringComparison.OrdinalIgnoreCase))
        {
            // ALL FUNCTIONS covers aggregates too (G-369); ALL PROCEDURES the procedures, ALL ROUTINES all three (G-429).
            if (!objectKey.StartsWith("all procedures ", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var function in model.Functions.Values.Where(function => InSchema(function.SchemaName)))
                {
                    dependencyIds.Add(function.Key);
                }

                foreach (var aggregate in model.Aggregates.Values.Where(aggregate => InSchema(aggregate.SchemaName)))
                {
                    dependencyIds.Add(aggregate.Key);
                }
            }

            if (!objectKey.StartsWith("all functions ", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var procedure in model.Procedures.Values.Where(procedure => InSchema(procedure.SchemaName)))
                {
                    dependencyIds.Add(procedure.Key);
                }
            }
        }
        else if (objectKey.StartsWith("foreign data wrapper:", StringComparison.Ordinal) || objectKey.StartsWith("server:", StringComparison.Ordinal))
        {
            // A grant on a foreign data wrapper or server comes after it (G-132); the node is keyed as the grant names it.
            if (model.ForeignDataWrappers.ContainsKey(objectKey) || model.ForeignServers.ContainsKey(objectKey))
            {
                dependencyIds.Add(objectKey);
            }
        }
        else if (grant.ObjectName is { } objectName)
        {
            // A grant on one named object (or on columns of one table) comes after that object (G-65).
            var schemaName = grant.SchemaName ?? "public";
            bool Named(string? candidateSchema, string candidateName)
                => string.Equals(candidateSchema ?? "public", schemaName, StringComparison.Ordinal)
                    && string.Equals(candidateName, objectName, StringComparison.Ordinal);

            if (objectKey.StartsWith("table:", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var table in model.Tables.Values.Where(table => Named(table.SchemaName, table.Name)))
                {
                    dependencyIds.Add(table.Key);
                }

                foreach (var view in model.Views.Values.Where(view => Named(view.SchemaName, view.Name)))
                {
                    dependencyIds.Add(view.Key);
                }
            }
            else if (objectKey.StartsWith("sequence:", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var sequence in model.Sequences.Values.Where(sequence => Named(sequence.SchemaName, sequence.Name)))
                {
                    dependencyIds.Add(sequence.Key);
                }
            }
            else if (objectKey.StartsWith("function:", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var function in model.Functions.Values.Where(function => Named(function.SchemaName, GrantExpansion.RoutineObjectName(function))))
                {
                    dependencyIds.Add(function.Key);
                }

                // An aggregate is granted as a function (GRANT ... ON FUNCTION app.ag(int)): the grant comes after it, and is given again when it is dropped and
                // created (G-369).
                foreach (var aggregate in model.Aggregates.Values.Where(aggregate => Named(aggregate.SchemaName, GrantExpansion.RoutineObjectName(aggregate))))
                {
                    dependencyIds.Add(aggregate.Key);
                }
            }
            else if (objectKey.StartsWith("procedure:", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var procedure in model.Procedures.Values.Where(procedure => Named(procedure.SchemaName, GrantExpansion.RoutineObjectName(procedure))))
                {
                    dependencyIds.Add(procedure.Key);
                }
            }
            else if (objectKey.StartsWith("type:", StringComparison.OrdinalIgnoreCase))
            {
                // A type or a domain (G-337), and a revoked default on one: after it, and given again when it is dropped and created.
                foreach (var type in model.Types.Values.Where(type => Named(type.SchemaName, type.Name)))
                {
                    dependencyIds.Add(type.Key);
                }
            }
        }
    }

    /// <summary>
    /// Adds edges from a foreign key to the key on the referenced table that PostgreSQL uses to enforce
    /// it: a PRIMARY KEY or UNIQUE constraint, or a plain unique index, over exactly the referenced columns
    /// (in any order). A foreign key with no column list targets the referenced table's primary key.
    /// </summary>
    /// <summary>
    /// A <c>NOT VALID</c> check on a parent is inherited by its children as <c>NOT VALID</c>, and PostgreSQL refuses a child's own valid constraint of the same name
    /// after that (<c>42P17</c>, "conflicts with NOT VALID constraint"). Added the other way round the two merge: the child keeps its valid constraint and the parent's is
    /// <c>NOT VALID</c>. So the parent's constraint is created after the same-named constraints of its descendants (G-234).
    /// </summary>
    private static void AddInheritedMergeDependencies(DatabaseModel model, ConstraintDefinition constraint, ISet<string> dependencyIds)
    {
        if (!TryResolveTableKey(model, constraint.SchemaName, constraint.TableName, out var tableKey))
        {
            return;
        }

        var descendants = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var pending = new Queue<string>();
        pending.Enqueue(tableKey);
        while (pending.Count > 0)
        {
            var parent = pending.Dequeue();
            foreach (var table in model.Tables.Values)
            {
                var isChild = table.InheritsFrom.Contains(parent, Hkmast.Parser.SqlIdentifiers.NameComparer)
                    || (table.PartitionOfTableName is not null && TryResolveTableKey(model, table.PartitionOfSchemaName ?? table.SchemaName, table.PartitionOfTableName, out var partitionParent)
                        && string.Equals(partitionParent, parent, StringComparison.Ordinal));
                if (isChild && descendants.Add(table.Key))
                {
                    pending.Enqueue(table.Key);
                }
            }
        }

        foreach (var other in model.Constraints.Values)
        {
            // A primary or unique key, or an exclusion constraint, a partition has under another name is adopted by the parent's equivalent one, so it must exist first (G-237, G-296).
            var adoptable = string.Equals(other.ConstraintType, constraint.ConstraintType, StringComparison.Ordinal)
                && constraint.ConstraintType is { } keyType && (keyType.Contains("PRIMARY", StringComparison.OrdinalIgnoreCase) || keyType.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) || keyType.Contains("EXCLU", StringComparison.OrdinalIgnoreCase));
            if ((!adoptable && !string.Equals(other.Name, constraint.Name, StringComparison.Ordinal))
                || string.Equals(other.Key, constraint.Key, StringComparison.Ordinal)
                || !TryResolveTableKey(model, other.SchemaName, other.TableName, out var otherTableKey)
                || !descendants.Contains(otherTableKey))
            {
                continue;
            }

            dependencyIds.Add(other.Key);
        }
    }

    /// <summary>
    /// An index on a partitioned table is made on every partition too, under the first free name PostgreSQL finds there. A partition's own index with such a name is created first,
    /// so the clone takes another and the two do not collide (G-250): the parent's index is created after the indexes of its partitions. An index
    /// <c>ON ONLY</c> the parent is created after its partitions too (G-412). A partition's index equivalent to the parent's and attached to nothing is the exception: the
    /// parent's would adopt it, so it is created after the parent's instead (G-422).
    /// </summary>
    private static void AddPartitionIndexDependencies(DatabaseModel model, IndexDefinition index, ISet<string> dependencyIds)
    {
        // A partition's index attached to an index ON ONLY the parent (G-414) is attached once both exist; one attached to a whole parent is made first, for the parent's
        // CREATE INDEX to adopt it, which the parent's own dependencies below order.
        // A whole index with a rival on its table is created ON ONLY too (G-423).
        if (index.AttachedTo is { } attachedTo && model.Indexes.TryGetValue(attachedTo, out var parentIndex) && (parentIndex.IsOnly || IsCreatedOnOnly(model, parentIndex)))
        {
            dependencyIds.Add(parentIndex.Key);
        }

        if (!TryResolveTableKey(model, index.SchemaName, index.TableName, out var tableKey))
        {
            return;
        }

        // A whole index on an ancestor adopts an equivalent index of this partition that is attached to nothing (G-422): this one is created after it, so PostgreSQL makes
        // the ancestor's own index here and leaves this one apart, as written.
        if (index.AttachedTo is null)
        {
            foreach (var ancestor in WholeAncestorIndexesThatWouldAdopt(model, tableKey, index))
            {
                dependencyIds.Add(ancestor.Key);
            }
        }

        if (!model.TryGetTable(tableKey, out var table) || table is null || table.PartitionStrategy is null)
        {
            return;
        }

        var descendants = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var pending = new Queue<string>();
        pending.Enqueue(tableKey);
        while (pending.Count > 0)
        {
            var parent = pending.Dequeue();
            foreach (var candidate in model.Tables.Values)
            {
                if (candidate.PartitionOfTableName is not null
                    && TryResolveTableKey(model, candidate.PartitionOfSchemaName ?? candidate.SchemaName, candidate.PartitionOfTableName, out var parentKey)
                    && string.Equals(parentKey, parent, StringComparison.Ordinal)
                    && descendants.Add(candidate.Key))
                {
                    pending.Enqueue(candidate.Key);
                }
            }
        }

        // An index ON ONLY the partitioned table (G-412) is made on the parent alone only if its partitions exist first: a partition created after it gets a clone of it.
        // It makes no clone, so no partition's index can collide with one: it need not wait for them, and the indexes attached to it wait for it instead (G-414). A whole
        // index with a rival (G-423) is created so too, and PostgreSQL names the indexes it is given on the partitions without one of the project's.
        if (index.IsOnly || IsCreatedOnOnly(model, index))
        {
            foreach (var descendant in descendants)
            {
                dependencyIds.Add(descendant);
            }

            return;
        }

        // A partition's index attached to nothing matters to the parent's CREATE INDEX only by its name: one equivalent to the parent's waits for it instead (G-422), and one
        // whose name the parent's clone there cannot take need not be first. Leaving those out keeps two such pairs on one partition from waiting on each other in a cycle.
        var cloneKeys = CloneKeyElements(index);
        foreach (var other in model.Indexes.Values)
        {
            if (!string.Equals(other.Key, index.Key, StringComparison.Ordinal)
                && TryResolveTableKey(model, other.SchemaName, other.TableName, out var otherTableKey)
                && descendants.Contains(otherTableKey)
                && !(other.AttachedTo is null && PartitionIndexEquivalence.AreEquivalent(index, other))
                && !(other.AttachedTo is null && cloneKeys is not null && !CloneCouldBeNamed(model, index, cloneKeys, other)))
            {
                dependencyIds.Add(other.Key);
            }
        }
    }

    /// <summary>
    /// True for a whole index on a partitioned table that has a rival there (G-423, <see cref="RivalPartitionIndexes"/>): publish creates it <c>ON ONLY</c> the table and
    /// attaches its partitions' indexes by name, so it adopts nothing.
    /// </summary>
    private static bool IsCreatedOnOnly(DatabaseModel model, IndexDefinition index)
        => RivalPartitionIndexes.IsCreatedOnOnly(index, model.Tables, model.Indexes.Values);

    /// <summary>The key elements PostgreSQL names a clone of <paramref name="index"/> from: those it was declared with, or its columns; null for an expression read without its tree.</summary>
    private static IReadOnlyList<Hkmast.Parser.IndexKeyElementNode>? CloneKeyElements(IndexDefinition index)
        => index.DeclarationNode?.KeyElements is { Count: > 0 } declared && declared.Count == index.KeyElements.Count
            ? declared
            : index.KeyElements.Count > 0 && index.KeyElements.All(static element => element.Name is not null)
                ? index.KeyElements.Select(static element => new Hkmast.Parser.IndexKeyElementNode(element.Name, null, null, null, [], false, null)).ToList()
                : null;

    /// <summary>
    /// True when the clone of <paramref name="parent"/> PostgreSQL makes on <paramref name="partitionIndex"/>'s table could be given <paramref name="partitionIndex"/>'s name: it
    /// is one of the names <c>ChooseIndexName</c> tries there (<c>t_a_idx</c>, <c>t_a_idx1</c>, ...), as far as the relations of the schema could push the number (G-250, G-422).
    /// </summary>
    private static bool CloneCouldBeNamed(DatabaseModel model, IndexDefinition parent, IReadOnlyList<Hkmast.Parser.IndexKeyElementNode> keys, IndexDefinition partitionIndex)
    {
        if (partitionIndex.TableName is null)
        {
            return true;
        }

        var limit = model.Tables.Count + model.Indexes.Count + model.Views.Count + model.Sequences.Count + 2;
        var tried = 0;
        var chosen = Hkmast.Parser.GeneratedIndexNames.Choose(partitionIndex.TableName, keys, parent.IncludeColumns,
            candidate => !Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(candidate, partitionIndex.Name) && ++tried < limit);
        return Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(chosen, partitionIndex.Name);
    }

    /// <summary>The keys of the tables <paramref name="tableKey"/> is a partition of, at any depth; empty for a table that is not a partition.</summary>
    private static HashSet<string> PartitionAncestors(DatabaseModel model, string tableKey)
    {
        var ancestors = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var current = tableKey;
        while (model.TryGetTable(current, out var table) && table?.PartitionOfTableName is { } parentName
            && TryResolveTableKey(model, table.PartitionOfSchemaName ?? table.SchemaName, parentName, out var parentKey)
            && ancestors.Add(parentKey))
        {
            current = parentKey;
        }

        return ancestors;
    }

    /// <summary>
    /// The whole indexes (not <c>ON ONLY</c>) on the tables <paramref name="tableKey"/> is a partition of, at any depth, that are equivalent to <paramref name="index"/>: each
    /// would adopt it if it existed first (G-422).
    /// </summary>
    private static IEnumerable<IndexDefinition> WholeAncestorIndexesThatWouldAdopt(DatabaseModel model, string tableKey, IndexDefinition index)
    {
        var ancestors = PartitionAncestors(model, tableKey);
        if (ancestors.Count == 0)
        {
            return [];
        }

        return model.Indexes.Values
            .Where(other => !other.IsOnly
                && !IsCreatedOnOnly(model, other)
                && !string.Equals(other.Key, index.Key, StringComparison.Ordinal)
                && TryResolveTableKey(model, other.SchemaName, other.TableName, out var otherTableKey)
                && ancestors.Contains(otherTableKey)
                && PartitionIndexEquivalence.AreEquivalent(other, index))
            .ToArray();
    }

    /// <summary>
    /// A foreign key to a partitioned table also makes one constraint per partition of the referenced table on PostgreSQL 16 and 17, named after the table and column with the first free number
    /// (<c>fk_a_fkey1</c>, <c>fk_a_fkey2</c>, ...). The explicit foreign keys of a scaffolded project carry the numbers the source database ended up with (<c>fk_a_fkey</c>, <c>fk_a_fkey4</c>,
    /// <c>fk_a_fkey12</c>), which only fit if they are created in that order, so a foreign key is created after the one of the same stem with the next lower number (G-252).
    /// </summary>
    private static void AddForeignKeyNumberOrderDependencies(DatabaseModel model, ConstraintDefinition constraint, ISet<string> dependencyIds)
    {
        if (!ReferencesPartitionedTable(model, constraint) || !TryResolveTableKey(model, constraint.SchemaName, constraint.TableName, out var tableKey))
        {
            return;
        }

        var (stem, number) = SplitTrailingNumber(constraint.Name);
        ConstraintDefinition? predecessor = null;
        var predecessorNumber = -1;
        foreach (var other in model.Constraints.Values)
        {
            if (string.Equals(other.Key, constraint.Key, StringComparison.Ordinal)
                || !ReferencesPartitionedTable(model, other)
                || !TryResolveTableKey(model, other.SchemaName, other.TableName, out var otherTableKey)
                || !string.Equals(otherTableKey, tableKey, StringComparison.Ordinal))
            {
                continue;
            }

            var (otherStem, otherNumber) = SplitTrailingNumber(other.Name);
            if (string.Equals(otherStem, stem, StringComparison.Ordinal) && otherNumber < number && otherNumber > predecessorNumber)
            {
                predecessor = other;
                predecessorNumber = otherNumber;
            }
        }

        if (predecessor is not null)
        {
            dependencyIds.Add(predecessor.Key);
        }
    }

    private static bool ReferencesPartitionedTable(DatabaseModel model, ConstraintDefinition constraint)
        => !string.IsNullOrWhiteSpace(constraint.ForeignKeyReferencedTable)
            && TryResolveTableKey(model, constraint.ForeignKeyReferencedSchemaName ?? constraint.SchemaName, constraint.ForeignKeyReferencedTable, out var referencedKey)
            && model.TryGetTable(referencedKey, out var referenced) && referenced is { PartitionStrategy: not null };

    private static (string Stem, int Number) SplitTrailingNumber(string name)
    {
        var end = name.Length;
        while (end > 0 && char.IsAsciiDigit(name[end - 1]))
        {
            end--;
        }

        return (name[..end], end == name.Length || !int.TryParse(name[end..], System.Globalization.CultureInfo.InvariantCulture, out var number) ? 0 : number);
    }

    private static void AddReferencedKeyDependencies(DatabaseModel model, ConstraintDefinition foreignKey, ISet<string> dependencyIds)
    {
        if (string.IsNullOrWhiteSpace(foreignKey.ForeignKeyReferencedTable)
            || !TryResolveTableKey(model, foreignKey.ForeignKeyReferencedSchemaName ?? foreignKey.SchemaName, foreignKey.ForeignKeyReferencedTable, out var targetTableKey))
        {
            return;
        }

        var referencedColumns = foreignKey.ForeignKeyReferencedColumns;

        // A partition has the keys of its parent (a partition's own keys are the parent's, G-231), so a foreign key to a partition needs the parent's key, and its parent's.
        var targetTableKeys = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer) { targetTableKey };
        for (var current = model.TryGetTable(targetTableKey, out var targetTable) ? targetTable : null;
             current?.PartitionOfTableName is not null && TryResolveTableKey(model, current.PartitionOfSchemaName ?? current.SchemaName, current.PartitionOfTableName, out var parentKey) && targetTableKeys.Add(parentKey);
             current = model.TryGetTable(parentKey, out var parentTable) ? parentTable : null)
        {
        }

        foreach (var candidate in model.Constraints.Values)
        {
            if (string.Equals(candidate.Key, foreignKey.Key, StringComparison.Ordinal)
                || !TryResolveTableKey(model, candidate.SchemaName, candidate.TableName, out var candidateTableKey)
                || !targetTableKeys.Contains(candidateTableKey))
            {
                continue;
            }

            var candidateKind = candidate.ConstraintType?.Trim().Replace('_', ' ').ToUpperInvariant();
            var isPrimaryKey = candidateKind is "PRIMARY KEY" or "CONSTR PRIMARY" or "P" or "PK";
            var isUnique = candidateKind is "UNIQUE" or "CONSTR UNIQUE" or "U";

            if ((isPrimaryKey && (referencedColumns.Count == 0 || SameColumnSet(referencedColumns, candidate.PrimaryKeyColumns)))
                || (isUnique && referencedColumns.Count > 0 && SameColumnSet(referencedColumns, candidate.UniqueColumns)))
            {
                dependencyIds.Add(candidate.Key);
            }
        }

        if (referencedColumns.Count == 0)
        {
            return;
        }

        foreach (var index in model.Indexes.Values)
        {
            // Only a non-partial unique index over plain columns can enforce a foreign key.
            if (index.IsUnique
                && string.IsNullOrWhiteSpace(index.RawPredicateExpression)
                && index.KeyElements.All(static element => string.IsNullOrWhiteSpace(element.RawExpression))
                && TryResolveTableKey(model, index.SchemaName, index.TableName, out var indexTableKey)
                && targetTableKeys.Contains(indexTableKey)
                && SameColumnSet(referencedColumns, index.KeyColumns))
            {
                dependencyIds.Add(index.Key);
            }
        }
    }

    /// <summary>
    /// A table written with <c>LIKE source INCLUDING ...</c> copies, when it is created, the source's constraints, indexes, and statistics that the options
    /// name (G-221). They are their own statements, after the source's <c>CREATE TABLE</c>, so the table is created after each of them, not only after the
    /// source; the edge to the source itself is one of the table's <see cref="ISemanticNode.ReferencedTables"/>.
    /// </summary>
    private static void AddLikeDependencies(DatabaseModel model, TableDefinition table, ISet<string> dependencyIds)
    {
        foreach (var like in table.LikeClauses.Where(static like => like.SourceKind is null))
        {
            var sourceKey = DatabaseModel.CreateKey(like.SchemaName, like.Name);
            bool OnSource(string? schemaName, string? tableName)
                => tableName is not null && string.Equals(DatabaseModel.CreateKey(schemaName, tableName), sourceKey, StringComparison.Ordinal);

            foreach (var constraint in model.Constraints.Values.Where(constraint => OnSource(constraint.SchemaName, constraint.TableName)))
            {
                var kind = constraint.ConstraintType?.Trim().Replace('_', ' ').ToUpperInvariant();
                if ((like.Includes(Hkmast.Parser.TableLikeNode.Constraints) && kind is "CHECK" or "CONSTR CHECK" or "C")
                    || (like.Includes(Hkmast.Parser.TableLikeNode.Indexes) && kind is "PRIMARY KEY" or "CONSTR PRIMARY" or "P" or "UNIQUE" or "CONSTR UNIQUE" or "U" or "EXCLUDE" or "EXCLUSION" or "CONSTR EXCLUSION" or "X"))
                {
                    dependencyIds.Add(constraint.Key);
                }
            }

            // A partition gets its parent's CHECKs, which the clause copies too, from the parent's own statements (G-494).
            var ancestors = like.Includes(Hkmast.Parser.TableLikeNode.Constraints) ? PartitionAncestors(model, sourceKey) : [];
            foreach (var check in model.Constraints.Values.Where(constraint => constraint.TableName is not null
                && ancestors.Contains(DatabaseModel.CreateKey(constraint.SchemaName, constraint.TableName))
                && string.Equals(constraint.ConstraintType?.Trim(), "CHECK", StringComparison.OrdinalIgnoreCase)))
            {
                dependencyIds.Add(check.Key);
            }

            if (like.Includes(Hkmast.Parser.TableLikeNode.Indexes))
            {
                foreach (var index in model.Indexes.Values.Where(index => OnSource(index.SchemaName, index.TableName)))
                {
                    dependencyIds.Add(index.Key);
                }
            }

            if (like.Includes(Hkmast.Parser.TableLikeNode.Statistics))
            {
                foreach (var statistics in model.Statistics.Values.Where(statistics => OnSource(statistics.TableSchemaName, statistics.TableName)))
                {
                    dependencyIds.Add(statistics.Key);
                }
            }
        }
    }

    private static bool SameColumnSet(IReadOnlyCollection<string> left, IReadOnlyCollection<string> right)
        => left.Count > 0
            && left.Count == right.Count
            && left.All(column => right.Contains(column, Hkmast.Parser.SqlIdentifiers.NameComparer));

    private static void AddTableDependencies(DatabaseModel model, string? schemaName, IEnumerable<string> references, ISet<string> dependencyIds)
    {
        foreach (var reference in references)
        {
            AddTableDependency(model, schemaName, reference, dependencyIds);
        }
    }

    private static void AddTypeDependencies(DatabaseModel model, string? schemaName, IEnumerable<string> references, ISet<string> dependencyIds)
    {
        foreach (var reference in references)
        {
            AddTypeDependency(model, schemaName, reference, dependencyIds);
        }
    }

    private static void AddFunctionDependencies(DatabaseModel model, string? schemaName, IEnumerable<string> references, ISet<string> dependencyIds)
    {
        foreach (var reference in references)
        {
            AddFunctionDependency(model, schemaName, reference, dependencyIds);
        }
    }

    /// <summary>A view, default, CHECK, index, or routine that uses one of the project's operators is created after it and dropped before it (G-138).</summary>
    private static void AddOperatorDependencies(DatabaseModel model, IEnumerable<string> operatorKeys, ISet<string> dependencyIds)
    {
        foreach (var key in operatorKeys)
        {
            if (model.Operators.ContainsKey(key))
            {
                dependencyIds.Add(key);
            }
        }
    }

    /// <summary>
    /// A column, index key, or range type that names one of the project's collations is created after it and dropped before it (G-148). A name that is not the project's
    /// (a built-in or operating-system collation such as <c>"C"</c>) adds nothing. An unqualified name is found as PostgreSQL finds it, along the search path the
    /// object resolves names on (G-353): a live database is read with the path pinned to <c>public</c>, so a collation in <c>public</c> comes back unqualified
    /// even when the project wrote <c>public.ci</c>. The one in the object's own schema is kept too (G-148): an extra edge to a collation only fixes an order,
    /// since a collation depends on nothing.
    /// </summary>
    private static void AddCollationDependencies(DatabaseModel model, string? schemaName, IEnumerable<string?> collationNames, ISet<string> dependencyIds)
    {
        foreach (var name in collationNames)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            // A collation's name as the parser writes it, a name with a dot in it quoted (G-376).
            if (Hkmast.Parser.SqlIdentifiers.FirstSeparator(name) >= 0)
            {
                AddCollation(name);
                continue;
            }

            foreach (var pathSchema in model.SearchPathFor(schemaName))
            {
                if (AddCollation(DatabaseModel.QualifyKey(pathSchema, name)))
                {
                    break;
                }
            }

            AddCollation(DatabaseModel.QualifyKey(schemaName, name));
        }

        bool AddCollation(string key)
        {
            if (model.TryGetCollation(key, out var collation) && collation is not null)
            {
                dependencyIds.Add(collation.Key);
                return true;
            }

            return false;
        }
    }

    /// <summary>
    /// An object whose expression names one of the project's text search configurations by a string (<c>to_tsvector('app.my_cfg', body)</c>, <c>'app.my_cfg'::regconfig</c>)
    /// is created after it and dropped before it (G-149). Nothing reads such a name as a reference, so the text of the expressions is searched for a string literal equal to
    /// the name of a configuration the project declares (qualified, or alone). A string that merely looks like one adds an edge that only fixes an order.
    /// </summary>
    private static void AddTextSearchConfigurationDependencies(DatabaseModel model, ISemanticNode node, ISet<string> dependencyIds)
    {
        if (model.TextSearchConfigurations.Count == 0)
        {
            return;
        }

        IEnumerable<string?> texts = node switch
        {
            TableDefinition table => table.Columns.SelectMany(static column => new[] { column.RawDefaultExpression, column.GeneratedExpression })
                .Concat(table.PartitionKeyElements.Select(static element => element.RawExpression)),
            IndexDefinition index => index.KeyElements.Select(static element => element.RawExpression).Append(index.RawPredicateExpression),
            // The CHECK's text is RawCheckExpression; CheckExpressionNode carries no text (G-371).
            ConstraintDefinition constraint => [constraint.RawCheckExpression, constraint.RawExclusionPredicateExpression, .. constraint.ExclusionElements.Select(static element => element.RawExpression)],
            TypeDefinition type => type.DomainCheckConstraints.Select(static check => (string?)check.RawExpression).Append(type.DomainRawDefaultExpression),
            StatisticsDefinition statistics => statistics.Elements.Select(static element => element.RawExpression),
            RuleDefinition rule => [rule.RawDefinition],
            ViewDefinition view => [view.RawBodyExpression],
            FunctionDefinition function => ParameterDefaults(function.Signature).Append(function.RawBody),
            ProcedureDefinition procedure => ParameterDefaults(procedure.Signature).Append(procedure.RawBody),
            TriggerDefinition trigger => [trigger.RawWhenCondition],
            PolicyDefinition policy => [policy.RawUsingExpression, policy.RawWithCheckExpression],
            _ => [],
        };

        foreach (var text in texts.Where(static text => !string.IsNullOrWhiteSpace(text)))
        {
            foreach (var literal in ObjectNameLiterals.StringLiterals(text))
            {
                AddConfigurationNamedBy(model, node.SchemaName, literal, dependencyIds);
            }
        }
    }

    /// <summary>
    /// A string literal read as PostgreSQL reads a <c>regconfig</c>: a possibly qualified identifier, an unquoted part folded to lower case and a quoted part kept as written
    /// (<c>'public."Cfg"'</c> is <c>public.Cfg</c>, <c>'public.Cfg'</c> is <c>public.cfg</c>), matched exactly (G-410). A name without a schema is found along the search path,
    /// and in the object's own schema too, which only fixes an order.
    /// </summary>
    private static void AddConfigurationNamedBy(DatabaseModel model, string? schemaName, string literal, ISet<string> dependencyIds)
    {
        var parts = Hkmast.Parser.SqlIdentifiers.SplitQualifiedName(literal);
        switch (parts.Count)
        {
            case 2:
                TryAddConfiguration(model, parts[0], parts[1], dependencyIds);
                break;
            case 1:
                foreach (var pathSchema in model.SearchPathFor(schemaName))
                {
                    if (TryAddConfiguration(model, pathSchema, parts[0], dependencyIds))
                    {
                        break;
                    }
                }

                if (!string.IsNullOrWhiteSpace(schemaName))
                {
                    TryAddConfiguration(model, schemaName, parts[0], dependencyIds);
                }

                break;
        }
    }

    private static bool TryAddConfiguration(DatabaseModel model, string? schemaName, string name, ISet<string> dependencyIds)
    {
        if (!model.TextSearchConfigurations.TryGetValue(DatabaseModel.CreateTextSearchConfigurationKey(schemaName, name), out var configuration))
        {
            return false;
        }

        dependencyIds.Add(configuration.Key);
        return true;
    }

    /// <summary>
    /// What PostgreSQL resolves in an object's clauses when the object is created is created before it and dropped after it (G-371): the functions and aggregates
    /// they call, the types they cast to, and the operators they use, read from pg_query's trees of a column's default and generation expression, a partition key,
    /// an index's expressions and predicate, a <c>CHECK</c>, an exclusion constraint's elements and <c>WHERE</c>, a domain's checks and default, a policy's
    /// expressions (and the tables and views their subqueries read), a trigger's <c>WHEN</c>, and a statistics object's expressions. A query body (a view, a rule,
    /// a SQL routine) is read by <c>QueryBodyBindingPass</c> instead. An unqualified type or relation is found along the search path.
    /// </summary>
    private static void AddClauseDependencies(DatabaseModel model, ISemanticNode node, ISet<string> dependencyIds)
    {
        var trees = ClauseTrees(node).Where(static tree => !string.IsNullOrWhiteSpace(tree)).ToArray();
        if (trees.Length == 0)
        {
            return;
        }

        var schemaName = node.SchemaName;

        // A policy's expression may hold a subquery, and PostgreSQL resolves what it names, the relations it reads too, when the policy is created.
        var scope = OperandScopeOf(model, node);
        var names = node is PolicyDefinition ? ExpressionReferences.OfQueries(model, schemaName, trees, scope) : ExpressionReferences.Of(model, schemaName, trees, scope);
        AddFunctionDependencies(model, schemaName, names.Functions, dependencyIds);
        AddOperatorDependencies(model, names.OperatorKeys, dependencyIds);
        foreach (var type in names.Types)
        {
            AddAlongPath(model, schemaName, type, (schema, name) =>
            {
                var before = dependencyIds.Count;
                AddTypeDependency(model, schema, name, dependencyIds);
                return dependencyIds.Count > before;
            });
        }

        foreach (var relation in names.Relations)
        {
            AddAlongPath(model, schemaName, relation, (schema, name) =>
            {
                if (TryResolveKey<TableDefinition>(name, schema, model.TryGetTable, out var key) || TryResolveKey<ViewDefinition>(name, schema, model.TryGetView, out key))
                {
                    dependencyIds.Add(key);
                    return true;
                }

                return false;
            });
        }
    }

    /// <summary>What the names in a node's clauses stand for (G-407): the columns of the table the clause is on, or a domain's <c>VALUE</c>.</summary>
    private static OperandScope OperandScopeOf(DatabaseModel model, ISemanticNode node)
    {
        var (schemaName, tableName) = node switch
        {
            TableDefinition table => (table.SchemaName, table.Name),
            IndexDefinition index => (index.SchemaName, index.TableName),
            ConstraintDefinition constraint => (constraint.SchemaName, constraint.TableName),
            PolicyDefinition policy => (policy.SchemaName, policy.TableName),
            TriggerDefinition trigger => (trigger.SchemaName, trigger.TableName),
            StatisticsDefinition statistics => (statistics.SchemaName, statistics.TableName),
            _ => (null, null),
        };

        if (node is TypeDefinition type)
        {
            return OperandScope.ForDomain(type);
        }

        return !string.IsNullOrWhiteSpace(tableName) && TryResolveTableKey(model, schemaName, tableName, out var key) && model.TryGetTable(key, out var found)
            ? OperandScope.ForTable(found)
            : OperandScope.None;
    }

    private static IEnumerable<string?> ClauseTrees(ISemanticNode node)
        => node switch
        {
            TableDefinition table => table.Columns
                .Select(static column => column.DeclarationNode)
                .OfType<Hkmast.Parser.ColumnNode>()
                .SelectMany(static column => new[] { column.DefaultExpressionAst, column.GeneratedExpressionAst })
                .Concat(table.DeclarationNode is Hkmast.Parser.TableNode declared ? declared.InheritedColumnDefaults.Select(static inherited => inherited.ExpressionAst) : [])
                .Concat(table.PartitionKeyElements.Select(static element => element.ExpressionAst)),
            IndexDefinition { DeclarationNode: { } index } => index.KeyElements.Select(static key => key.ExpressionAst).Append(index.PredicateAst),
            ConstraintDefinition { DeclarationNode: { } constraint } => constraint.ExclusionElements.Select(static element => element.ExpressionAst)
                .Append(constraint.CheckExpressionAst)
                .Append(constraint.ExclusionPredicateAst),
            TypeDefinition type => type.DomainCheckConstraints.Select(static check => check.ExpressionAst).Append(type.DomainDefaultExpressionAst),
            PolicyDefinition { DeclarationNode: Hkmast.Parser.PolicyNode policy } => [policy.UsingExpressionAst, policy.WithCheckExpressionAst],
            TriggerDefinition { DeclarationNode: Hkmast.Parser.TriggerNode trigger } => [trigger.WhenConditionAst],
            StatisticsDefinition statistics => statistics.Elements.Select(static element => element.ExpressionAst),
            _ => [],
        };

    /// <summary>
    /// A routine parameter's <c>DEFAULT</c> is resolved when the routine is created, whatever its language, so what it names comes first and is dropped
    /// after it (G-370): a function it calls, a type it casts to, an operator, a sequence it names (<c>nextval('s')</c>). Its collations are read with the
    /// other expressions' (<see cref="ExpressionCollations"/>), its text search configurations by <see cref="AddTextSearchConfigurationDependencies"/>.
    /// </summary>
    private static void AddParameterDefaultDependencies(DatabaseModel model, string? schemaName, Hkmast.Parser.RoutineSignature? signature, ISet<string> dependencyIds)
    {
        if (signature is null || signature.Parameters.All(static parameter => parameter.DefaultExpressionAst is null && parameter.DefaultExpression is null))
        {
            return;
        }

        var names = ExpressionReferences.Of(model, schemaName, signature.Parameters.Select(static parameter => parameter.DefaultExpressionAst));
        AddFunctionDependencies(model, schemaName, names.Functions, dependencyIds);
        AddTypeDependencies(model, schemaName, names.Types, dependencyIds);
        AddOperatorDependencies(model, names.OperatorKeys, dependencyIds);
        foreach (var text in ParameterDefaults(signature))
        {
            AddSequencesNamedIn(model, schemaName, text, dependencyIds);
        }
    }

    private static IEnumerable<string?> ParameterDefaults(Hkmast.Parser.RoutineSignature? signature)
        => signature?.Parameters.Select(static parameter => parameter.DefaultExpression) ?? [];

    private static void AddTableDependency(DatabaseModel model, string? schemaName, string? reference, ISet<string> dependencyIds)
    {
        if (TryResolveTableKey(model, schemaName, reference, out var key))
        {
            dependencyIds.Add(key);
        }
        else if (model.FindSequence(schemaName, reference) is { } sequence)
        {
            // A query may read a sequence as a relation (SELECT last_value FROM seq, G-231).
            dependencyIds.Add(sequence.Key);
        }
    }

    /// <summary>
    /// A view that groups by a table's primary key may select the table's other columns, which PostgreSQL allows through the functional dependency; it checks that
    /// when the view is created, so the key must exist first (G-231). Only a view with a <c>GROUP BY</c> gets the edge, and only to the primary keys of the tables it reads.
    /// </summary>
    private static void AddPrimaryKeyDependencies(DatabaseModel model, ViewDefinition view, ISet<string> dependencyIds)
    {
        if (string.IsNullOrWhiteSpace(view.RawBodyExpression) || !GroupByRegex.IsMatch(view.RawBodyExpression))
        {
            return;
        }

        var tableKeys = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var reference in view.ReferencedTables)
        {
            if (TryResolveTableKey(model, view.SchemaName, reference, out var tableKey))
            {
                tableKeys.Add(tableKey);
            }
        }

        foreach (var constraint in model.Constraints.Values)
        {
            if (constraint.ConstraintType?.Trim().Replace('_', ' ').ToUpperInvariant() is "PRIMARY KEY" or "CONSTR PRIMARY" or "P" or "PK"
                && TryResolveTableKey(model, constraint.SchemaName, constraint.TableName, out var constraintTableKey)
                && tableKeys.Contains(constraintTableKey))
            {
                dependencyIds.Add(constraint.Key);
            }
        }
    }

    private static readonly System.Text.RegularExpressions.Regex GroupByRegex = new(@"\bGROUP\s+BY\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static void AddTypeDependency(DatabaseModel model, string? schemaName, string? reference, ISet<string> dependencyIds)
    {
        if (TryResolveTypeKey(model, schemaName, reference, out var key))
        {
            dependencyIds.Add(key);
            return;
        }

        // A table or view name is also a type (its row type); depend on it so a routine or column that uses that
        // row type is ordered after the table or view (G-50).
        if (TryResolveTableKey(model, schemaName, reference, out var tableKey))
        {
            dependencyIds.Add(tableKey);
        }
        else if (TryResolveKey<ViewDefinition>(reference, schemaName, model.TryGetView, out var viewKey))
        {
            dependencyIds.Add(viewKey);
        }
        else if (MultirangeTypes.FindRange(model, schemaName, reference) is { } range)
        {
            // A multirange is created with its range (G-204).
            dependencyIds.Add(range.Key);
        }
    }

    private static void AddFunctionDependency(DatabaseModel model, string? schemaName, string? reference, ISet<string> dependencyIds)
    {
        if (TryResolveFunctionKey(model, schemaName, reference, out var key))
        {
            dependencyIds.Add(key);
            return;
        }

        // A call that is no project function may be one of the project's aggregates (G-130); it does not say which overload, so all of them.
        foreach (var aggregate in AggregateReferences.Find(model, schemaName, reference))
        {
            dependencyIds.Add(aggregate.Key);
        }
    }

    private static bool TryResolveTableKey(DatabaseModel model, string? schemaName, string? reference, out string key)
        => TryResolveKey<TableDefinition>(reference, schemaName, model.TryGetTable, out key);

    private static bool TryResolveTypeKey(DatabaseModel model, string? schemaName, string? reference, out string key)
        => TryResolveKey<TypeDefinition>(reference, schemaName, model.TryGetType, out key);

    private static bool TryResolveFunctionKey(DatabaseModel model, string? schemaName, string? reference, out string key)
    {
        // A call site or a trigger's EXECUTE FUNCTION names a routine without its argument types, but FunctionDefinition.Key is
        // overload-qualified (G-29), so an exact-key lookup only succeeds for a reference that spells them. The shared resolver
        // also matches by schema and name, including a schema-qualified reference (public.bump); this fallback used to compare
        // the bare declared name with the whole reference, so a qualified call had no edge and its caller could be created
        // before the function (G-54).
        var function = FunctionReferences.Resolve(model, schemaName, reference);
        key = function?.Key ?? string.Empty;
        return function is not null;
    }

    private static readonly System.Text.RegularExpressions.Regex DeclareBlockRegex = new(
        @"\bDECLARE\b(?<declarations>.*?)\bBEGIN\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    // name [CONSTANT] type [COLLATE c] [NOT NULL] [DEFAULT | := | = expr]: the type is what follows the name (and CONSTANT) up to one of those words.
    private static readonly System.Text.RegularExpressions.Regex DeclaredVariableRegex = new(
        @"^\s*[\w\x22]+\s+(?:CONSTANT\s+)?(?<type>[\w.\x22]+(?:\s*%\s*(?:ROW)?TYPE)?)(?:\s*\[\s*\d*\s*\])*\s*(?:COLLATE\b|NOT\b|DEFAULT\b|:=|=|$)",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline | System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// A PL/pgSQL function resolves the types its variables are declared with when it is created, so it needs them to exist (G-231): <c>DECLARE v mytype;</c> depends on
    /// <c>mytype</c>, and <c>r tbl%ROWTYPE</c> (or <c>col%TYPE</c>) on the table. Only the <c>DECLARE ... BEGIN</c> sections are read, each declaration up to its first
    /// <c>;</c>; a name that is no project type or table adds nothing, so a built-in type or a cursor is harmless.
    /// </summary>
    private static void AddDeclaredVariableDependencies(DatabaseModel model, string? schemaName, string? language, string? rawBody, ISet<string> dependencyIds)
    {
        if (!string.Equals(language, "plpgsql", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(rawBody))
        {
            return;
        }

        foreach (System.Text.RegularExpressions.Match block in DeclareBlockRegex.Matches(rawBody))
        {
            foreach (var declaration in block.Groups["declarations"].Value.Split(';'))
            {
                var match = DeclaredVariableRegex.Match(declaration);
                if (!match.Success)
                {
                    continue;
                }

                var type = match.Groups["type"].Value.Replace(((char)34).ToString(), string.Empty, StringComparison.Ordinal);
                var isRowType = type.Contains('%', StringComparison.Ordinal);
                var name = isRowType ? type[..type.IndexOf('%', StringComparison.Ordinal)].Trim() : type;
                if (isRowType)
                {
                    // tbl%ROWTYPE and tbl.col%TYPE name a table; a column's table is the name before its last dot.
                    var relation = type.Contains("%ROWTYPE", StringComparison.OrdinalIgnoreCase) || !name.Contains('.', StringComparison.Ordinal) ? name : name[..name.LastIndexOf('.')];
                    AddTableDependency(model, schemaName, relation, dependencyIds);
                }
                else
                {
                    AddTypeDependency(model, schemaName, name, dependencyIds);
                }
            }
        }
    }

    private static readonly System.Text.RegularExpressions.Regex CallRegex = new(
        @"(?<name>[\w.\x22]+)\s*\(",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));

    /// <summary>
    /// The project functions an expression's text calls (<c>DEFAULT foo(4)</c>), read as every <c>name(</c> that names one (G-231). A word that is no project function (a
    /// built-in, a type with modifiers) adds nothing.
    /// </summary>
    private static void AddCalledFunctionDependencies(DatabaseModel model, string? schemaName, string? text, ISet<string> dependencyIds)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        foreach (System.Text.RegularExpressions.Match match in CallRegex.Matches(text))
        {
            AddFunctionDependency(model, schemaName, match.Groups["name"].Value.Replace(((char)34).ToString(), string.Empty, StringComparison.Ordinal), dependencyIds);
        }
    }

    /// <summary>
    /// A column default such as <c>DEFAULT nextval('s.ticket_seq')</c> needs that sequence to exist first, so the table
    /// depends on it (G-56). Before defaults were captured this never mattered; now that they are deployed, creating
    /// the table first fails with <c>42P01</c>.
    /// </summary>
    private static void AddDefaultSequenceDependencies(DatabaseModel model, TableDefinition table, ISet<string> dependencyIds)
    {
        // A generation expression is resolved when the table is created, as a default is (G-373).
        foreach (var column in table.Columns)
        {
            AddSequencesNamedIn(model, table.SchemaName, column.RawDefaultExpression, dependencyIds);
            AddSequencesNamedIn(model, table.SchemaName, column.GeneratedExpression, dependencyIds);
        }
    }

    /// <summary>
    /// A SQL-language routine body is checked when the routine is created, so a sequence it names
    /// (<c>nextval('s.seq')</c>, <c>'s.seq'::regclass</c>) must exist first, and the routine depends on it (G-173). A PL/pgSQL
    /// body is not checked at <c>CREATE</c>, so it needs no ordering and is not read.
    /// </summary>
    private static void AddBodySequenceDependencies(DatabaseModel model, string? schemaName, string? language, string? rawBody, ISet<string> dependencyIds)
    {
        if (string.IsNullOrWhiteSpace(rawBody) || !string.Equals(language?.Trim(), "sql", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        AddSequencesNamedIn(model, schemaName, rawBody, dependencyIds);
    }

    /// <summary>
    /// A view, a materialized view, a <c>CHECK</c> or exclusion constraint, an index expression or predicate, a policy, or a trigger
    /// <c>WHEN</c> condition that names a sequence (<c>nextval('s.seq')</c>, <c>'s.seq'::regclass</c>) is created after it (G-174);
    /// PostgreSQL resolves the name when the object is created. A column default and a SQL routine body are read the same way.
    /// </summary>
    private static void AddExpressionSequenceDependencies(DatabaseModel model, ISemanticNode node, ISet<string> dependencyIds)
    {
        IEnumerable<string?> texts = node switch
        {
            IndexDefinition index => index.KeyElements.Select(static element => element.RawExpression).Append(index.RawPredicateExpression),
            ConstraintDefinition constraint => [constraint.RawCheckExpression, constraint.RawExclusionPredicateExpression, .. constraint.ExclusionElements.Select(static element => element.RawExpression)],
            ViewDefinition view => [view.RawBodyExpression],
            TriggerDefinition trigger => [trigger.RawWhenCondition],
            PolicyDefinition policy => [policy.RawUsingExpression, policy.RawWithCheckExpression],
            // A domain's checks (its default is read with the domain), a statistics object's expressions, a rule's condition and actions, a partition key (G-371).
            TypeDefinition type => type.DomainCheckConstraints.Select(static check => (string?)check.RawExpression),
            StatisticsDefinition statistics => statistics.Elements.Select(static element => element.RawExpression),
            RuleDefinition rule => [rule.RawDefinition],
            TableDefinition table => table.PartitionKeyElements.Select(static element => element.RawExpression),
            _ => [],
        };

        foreach (var text in texts)
        {
            AddSequencesNamedIn(model, node.SchemaName, text, dependencyIds);
        }
    }

    /// <summary>
    /// The objects a text names in string literals PostgreSQL resolves when the object holding the text is created: a sequence by <c>nextval('s')</c>
    /// (<c>currval</c>, <c>setval</c>), and the object an identifier type's literal names (G-373): <c>::regclass</c> a table, view, or sequence,
    /// <c>::regtype</c> a type, <c>::regproc</c> and <c>::regprocedure</c> every overload of the function (or aggregate) of that name, <c>::regoper</c> and
    /// <c>::regoperator</c> the operators of that name, <c>::regcollation</c> a collation, <c>::regdictionary</c> a text search dictionary. An unqualified
    /// name is found along the search path, as PostgreSQL finds it, and in the object's own schema too, which only fixes an order.
    /// </summary>
    private static void AddSequencesNamedIn(DatabaseModel model, string? schemaName, string? text, ISet<string> dependencyIds)
    {
        foreach (var sequence in ObjectNameLiterals.SequenceCalls(text))
        {
            AddAlongPath(model, schemaName, sequence, (schema, name) => AddSequence(model, schema, name, dependencyIds));
        }

        foreach (var (kind, name) in ObjectNameLiterals.Identifiers(text))
        {
            AddNamedByIdentifierLiteral(model, schemaName, kind, name, dependencyIds);
        }
    }

    private static void AddNamedByIdentifierLiteral(DatabaseModel model, string? schemaName, string kind, string name, ISet<string> dependencyIds)
    {
        // A function's or operator's argument list, and a type's modifiers or array brackets, are not part of the name.
        var end = name.IndexOfAny(['(', '[']);
        if (end >= 0)
        {
            name = name[..end].TrimEnd();
        }

        if (name.Length == 0)
        {
            return;
        }

        switch (kind)
        {
            case "regclass":
                AddAlongPath(model, schemaName, name, (schema, relation) =>
                {
                    if (TryResolveKey<TableDefinition>(relation, schema, model.TryGetTable, out var key)
                        || TryResolveKey<ViewDefinition>(relation, schema, model.TryGetView, out key)
                        || TryResolveKey<SequenceDefinition>(relation, schema, model.TryGetSequence, out key))
                    {
                        dependencyIds.Add(key);
                        return true;
                    }

                    return false;
                });
                break;
            case "regtype":
                AddAlongPath(model, schemaName, name, (schema, type) =>
                {
                    var before = dependencyIds.Count;
                    AddTypeDependency(model, schema, type, dependencyIds);
                    return dependencyIds.Count > before || (schema is not null && dependencyIds.Contains(DatabaseModel.CreateKey(schema, type)));
                });
                break;
            case "regproc" or "regprocedure":
                AddAlongPath(model, schemaName, name, (schema, routine) =>
                {
                    var qualified = schema is null ? routine : DatabaseModel.QualifyKey(schema, routine);
                    var (routineSchema, routineName) = Hkmast.Parser.SqlIdentifiers.TrySplitLastKeyPart(qualified, out var qualifier, out var last)
                        ? (Hkmast.Parser.SqlIdentifiers.Unquote(qualifier), last)
                        : ((string?)null, last);
                    var found = false;
                    foreach (var function in model.Functions.Values.Where(function => string.Equals(function.Name, routineName, StringComparison.Ordinal)
                        && string.Equals(function.SchemaName ?? "public", routineSchema ?? "public", StringComparison.Ordinal)))
                    {
                        dependencyIds.Add(function.Key);
                        found = true;
                    }

                    foreach (var aggregate in AggregateReferences.Find(model, null, qualified))
                    {
                        dependencyIds.Add(aggregate.Key);
                        found = true;
                    }

                    return found;
                });
                break;
            case "regoper" or "regoperator":
                AddOperatorDependencies(model, ExpressionReferences.Operators(model, schemaName, [name]), dependencyIds);
                break;
            case "regcollation":
                AddCollationDependencies(model, schemaName, [name], dependencyIds);
                break;
            case "regdictionary":
                AddAlongPath(model, schemaName, name, (schema, dictionary) =>
                {
                    if (model.TextSearchDictionaries.TryGetValue("tsdictionary:" + (schema is null ? dictionary : DatabaseModel.CreateKey(schema, dictionary)), out var found))
                    {
                        dependencyIds.Add(found.Key);
                        return true;
                    }

                    return false;
                });
                break;
        }
    }

    private static bool AddSequence(DatabaseModel model, string? schemaName, string name, ISet<string> dependencyIds)
    {
        if (TryResolveKey<SequenceDefinition>(name, schemaName, model.TryGetSequence, out var key))
        {
            dependencyIds.Add(key);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Offers <paramref name="name"/> to <paramref name="tryAdd"/> as PostgreSQL resolves it (G-373): a qualified name as it is (schema null); an unqualified
    /// one in the first schema of the object's search path that has it, and then in the object's own schema as well, which only fixes an order.
    /// </summary>
    private static void AddAlongPath(DatabaseModel model, string? schemaName, string name, Func<string?, string, bool> tryAdd)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (name.Contains('.', StringComparison.Ordinal))
        {
            tryAdd(null, name);
            return;
        }

        foreach (var pathSchema in model.SearchPathFor(schemaName))
        {
            if (tryAdd(pathSchema, name))
            {
                break;
            }
        }

        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            tryAdd(schemaName, name);
        }
    }

    /// <summary>
    /// A SQL-language procedure that <c>CALL</c>s another project procedure is created after it, because PostgreSQL checks the
    /// body when the procedure is created (G-175). A PL/pgSQL body is not checked, so two procedures that call each other need
    /// no order (and must not make a cycle). A procedure's own name is skipped, so recursion is not a cycle either.
    /// </summary>
    private static void AddCalledProcedureDependencies(DatabaseModel model, ProcedureDefinition procedure, ISet<string> dependencyIds)
    {
        if (!string.Equals(procedure.Language?.Trim(), "sql", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        foreach (var reference in procedure.ReferencedFunctions)
        {
            var called = FunctionReferences.ResolveProcedure(model, procedure.SchemaName, reference);
            if (called is not null && !string.Equals(called.Key, procedure.Key, StringComparison.Ordinal))
            {
                dependencyIds.Add(called.Key);
            }
        }
    }

    private static void AddOwnedSequenceDependencies(DatabaseModel model, TableDefinition table, ISet<string> dependencyIds)
    {
        foreach (var sequence in model.Sequences.Values)
        {
            // An owner written without its schema is the table the search path finds (ResolvedOwnedByTable, G-283); the keys compare exactly (G-411).
            var owner = sequence.ResolvedOwnedByTable ?? sequence.OwnedByTable;
            if (!string.IsNullOrWhiteSpace(owner)
                && string.Equals(owner.Trim(), table.Key, StringComparison.Ordinal))
            {
                dependencyIds.Add(sequence.Key);
            }
        }
    }

    /// <summary>
    /// PostgreSQL names an identity's sequence when the table is created, stepping past every relation of the schema that has the name then (G-476): the
    /// relations the model's name stepped past (<see cref="SequenceDefinition.NamesSteppedPast"/>) are created before the table, so the server picks the same
    /// name. A relation that needs the table itself (its own index or key) cannot come first; PostgreSQL refuses such a project in any order.
    /// </summary>
    private static void AddIdentityNameDependencies(DatabaseModel model, TableDefinition table, ISet<string> dependencyIds)
    {
        foreach (var sequence in model.Sequences.Values)
        {
            if (!sequence.IsIdentityOwned
                || sequence.NamesSteppedPast.Count == 0
                || !string.Equals((sequence.ResolvedOwnedByTable ?? sequence.OwnedByTable)?.Trim(), table.Key, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var key in sequence.NamesSteppedPast)
            {
                if (model.Sequences.ContainsKey(key) || model.Tables.ContainsKey(key) || model.Views.ContainsKey(key) || model.Types.ContainsKey(key))
                {
                    dependencyIds.Add(key);
                }
                else if (model.Indexes.TryGetValue(key, out var index) && !string.Equals(DatabaseModel.CreateKey(index.SchemaName, index.TableName ?? string.Empty), table.Key, StringComparison.Ordinal))
                {
                    dependencyIds.Add(key);
                }
                else if (model.Constraints.Values.FirstOrDefault(constraint => string.Equals(DatabaseModel.CreateKey(constraint.SchemaName, constraint.Name), key, StringComparison.Ordinal)
                        && !string.Equals(DatabaseModel.CreateKey(constraint.SchemaName, constraint.TableName ?? string.Empty), table.Key, StringComparison.Ordinal)) is { } constraint)
                {
                    dependencyIds.Add(constraint.Key);
                }
            }
        }
    }

    private static bool TryResolveKey<TNode>(
        string? reference,
        string? schemaName,
        TryGetNode<TNode> tryGetNode,
        out string key)
        where TNode : class, ISemanticNode
    {
        key = string.Empty;

        if (string.IsNullOrWhiteSpace(reference))
        {
            return false;
        }

        var trimmedReference = reference.Trim();
        if (tryGetNode(trimmedReference, out var node) && node is not null)
        {
            key = node.Key;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            var scopedReference = DatabaseModel.QualifyKey(schemaName, trimmedReference);
            if (tryGetNode(scopedReference, out node) && node is not null)
            {
                key = node.Key;
                return true;
            }
        }

        return false;
    }

    private delegate bool TryGetNode<TNode>(string key, out TNode? node)
        where TNode : class, ISemanticNode;
}

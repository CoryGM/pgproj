namespace Hkmast.Semantics;

public sealed class SemanticNode
{
    public required string Key { get; init; }

    public required string Kind { get; init; }

    public required ISemanticNode Source { get; init; }
}

public sealed class SemanticGraph
{
    public static SemanticGraph Empty => new();

    public Dictionary<string, SemanticNode> Nodes { get; } = new(Hkmast.Parser.SqlIdentifiers.NameComparer);

    public Dictionary<string, List<string>> Edges { get; } = new(Hkmast.Parser.SqlIdentifiers.NameComparer);

    public List<string> TopologicalOrder { get; } = [];
}

internal sealed class SemanticGraphPass
{
    public void Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        BuildNodes(model);
        BuildEdges(model);
        DetectCycles(model.SemanticGraph, diagnostics);
        TopologicalSort(model.SemanticGraph);
    }

    private static void BuildNodes(DatabaseModel model)
    {
        var graph = model.SemanticGraph;

        foreach (var node in model.GetAllNodes())
        {
            graph.Nodes.TryAdd(node.Key, new SemanticNode
            {
                Key = node.Key,
                Kind = node.Kind,
                Source = node,
            });
        }
    }

    private static void BuildEdges(DatabaseModel model)
    {
        var graph = model.SemanticGraph;

        foreach (var pair in graph.Nodes)
        {
            var dependencies = GetDependencies(pair.Value.Source, model)
                .Where(reference => !string.IsNullOrWhiteSpace(reference))
                .Where(graph.Nodes.ContainsKey)
                .Where(reference => !string.Equals(reference, pair.Key, StringComparison.Ordinal))
                .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
                .ToList();

            graph.Edges[pair.Key] = dependencies;
        }

        // TODO: Add weighted edges to distinguish strong dependencies (FK, type inheritance) from weak (expression references).
        // TODO: Add dependency categories (strong vs weak) for more granular script generation control.
        // TODO: Add script-phase grouping (pre, main, post) for ordering CREATE, ALTER, and constraint statements.
    }

    private static void DetectCycles(SemanticGraph graph, ICollection<SemanticDiagnostic> diagnostics)
    {
        var visitState = new Dictionary<string, VisitState>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var stack = new Stack<string>();
        var reportedCycles = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var key in graph.Nodes.Keys)
        {
            VisitNode(key, graph.Edges, visitState, stack, reportedCycles, diagnostics, key => graph.Nodes.TryGetValue(key, out var node) ? node.Source.Location : null);
        }
    }

    private static void TopologicalSort(SemanticGraph graph)
    {
        // Kahn's algorithm: Edges[key] = dependencies of key; dependencies must precede key.
        var inDegree = new Dictionary<string, int>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var reverseEdges = new Dictionary<string, List<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var key in graph.Nodes.Keys)
        {
            graph.Edges.TryGetValue(key, out var deps);
            inDegree[key] = deps?.Count ?? 0;

            // Stryker disable once block,statement : BuildEdges gives every node its edges, so a node never lacks them
            if (deps is null)
            {
                continue;
            }

            foreach (var dep in deps)
            {
                if (!reverseEdges.TryGetValue(dep, out var dependents))
                {
                    dependents = [];
                    reverseEdges[dep] = dependents;
                }

                dependents.Add(key);
            }
        }

        var queue = new Queue<string>(graph.Nodes.Keys.Where(key => inDegree.GetValueOrDefault(key) == 0));

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            graph.TopologicalOrder.Add(current);

            if (!reverseEdges.TryGetValue(current, out var dependents))
            {
                continue;
            }

            foreach (var dependent in dependents)
            {
                if (--inDegree[dependent] == 0)
                {
                    queue.Enqueue(dependent);
                }
            }
        }

        // TODO: Add cycle-aware topological sort handling for strongly connected components.
        // TODO: Group nodes by script phase (pre: types/tables, main: views/functions/indexes, post: constraints/grants).
    }

    /// <summary>
    /// A node's dependencies, without the edge from a base type's support function to the type, which a shell stands in for (G-267), and the one from a table to a
    /// function only its defaults call, which can be set after the function (G-484).
    /// </summary>
    private static IEnumerable<string> GetDependencies(ISemanticNode node, DatabaseModel model)
        => GetAllDependencies(node, model)
            .Where(reference => !BaseTypeSupport.IsShellEdge(model, node, reference) && !DeferrableDefaults.IsDefaultEdge(model, node, reference));

    private static IEnumerable<string> GetAllDependencies(ISemanticNode node, DatabaseModel model)
    {
        foreach (var table in node.ResolvedTables)
        {
            yield return table.Key;
        }

        foreach (var function in node.ResolvedFunctions)
        {
            yield return function.Key;
        }

        foreach (var type in node.ResolvedTypes)
        {
            yield return type.Key;
        }

        foreach (var table in node.ReferencedTables)
        {
            yield return table;
        }

        foreach (var function in node.ReferencedFunctions)
        {
            yield return function;
        }

        foreach (var type in node.ReferencedTypes)
        {
            yield return type;
        }

        if (node is TableDefinition tableNode)
        {
            foreach (var sequence in model.Sequences.Values)
            {
                // An owner written without its schema is the table the search path finds (ResolvedOwnedByTable, G-283); the keys compare exactly (G-411).
                var owner = sequence.ResolvedOwnedByTable ?? sequence.OwnedByTable;
                if (!string.IsNullOrWhiteSpace(owner)
                    && string.Equals(owner.Trim(), tableNode.Key, StringComparison.Ordinal))
                {
                    yield return sequence.Key;
                }
            }
        }

        // TODO: Add expression-level dependencies for CASE, WINDOW, CTE, and subquery constructs once expression mapping is richer.
    }

    private static void VisitNode(
        string key,
        IReadOnlyDictionary<string, List<string>> edges,
        IDictionary<string, VisitState> visitState,
        Stack<string> stack,
        ISet<string> reportedCycles,
        ICollection<SemanticDiagnostic> diagnostics,
        Func<string, SemanticLocation?> place)
    {
        if (visitState.TryGetValue(key, out var state))
        {
            // Stryker disable once block,statement : the next test, for a node being visited, is false for a visited one, and the method returns after it
            if (state == VisitState.Visited)
            {
                return;
            }

            if (state == VisitState.Visiting)
            {
                ReportCycle(key, stack, reportedCycles, diagnostics, place);
            }

            return;
        }

        visitState[key] = VisitState.Visiting;
        stack.Push(key);

        if (edges.TryGetValue(key, out var dependencies))
        {
            foreach (var dependency in dependencies)
            {
                VisitNode(dependency, edges, visitState, stack, reportedCycles, diagnostics, place);
            }
        }

        stack.Pop();
        visitState[key] = VisitState.Visited;
    }

    private static void ReportCycle(
        string key,
        Stack<string> stack,
        ISet<string> reportedCycles,
        ICollection<SemanticDiagnostic> diagnostics,
        Func<string, SemanticLocation?> place)
    {
        var path = stack.Reverse().ToArray();
        var cycleStart = Array.FindIndex(path, candidate => string.Equals(candidate, key, StringComparison.Ordinal));

        // Stryker disable once block,statement : a node being visited is always on the stack, so its index is never negative
        if (cycleStart < 0)
        {
            return;
        }

        var cycle = path[cycleStart..].Concat([key]).ToArray();
        // Stryker disable once string : each edge back to a node being visited is met once, so no cycle is found twice, and the keys of two different cycles never join into the same text without a separator either
        var signature = string.Join("->", cycle);

        // Stryker disable once block,statement : each edge back to a node being visited is met once, so no cycle is found twice
        if (!reportedCycles.Add(signature))
        {
            return;
        }

        diagnostics.Add(SemanticDiagnostics.Error(
            $"Dependency cycle detected in semantic graph: {string.Join(" -> ", cycle)}.",
            // The first object of the cycle is where it is shown (G-309e).
            place(cycle[0]),
            nameof(SemanticGraphPass)));
    }

    private enum VisitState
    {
        Visiting,
        Visited,
    }
}

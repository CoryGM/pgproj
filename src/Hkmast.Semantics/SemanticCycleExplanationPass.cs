using System.Text;

namespace Hkmast.Semantics;

internal sealed class SemanticCycleExplanationPass
{
    public void Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        var graph = model.SemanticGraph;
        var cycles = FindCycles(graph);

        foreach (var detectedCycle in cycles)
        {
            // Stryker disable once block,statement : a cycle found has its first node twice, so it is never empty
            if (detectedCycle.Length == 0)
            {
                continue;
            }

            var cycle = BuildCyclePath(detectedCycle[0], graph);
            // Stryker disable once block : the first node of a cycle found always leads back to itself, so the path built from it is never empty
            if (cycle.Length == 0)
            {
                cycle = detectedCycle;
            }

            var explanation = new StringBuilder();
            explanation.AppendLine($"Dependency cycle explanation: {string.Join(" -> ", cycle.Select(node => FormatNodeLabel(node, graph)))}.");
            explanation.AppendLine("Cycle edges:");

            for (var i = 0; i < cycle.Length - 1; i++)
            {
                explanation.Append("- ");
                explanation.AppendLine(ExplainEdge(cycle[i], cycle[i + 1], graph));
            }

            // TODO: Include expression-level snippets once dependency edges capture richer expression provenance.
            // TODO: Highlight the specific AST nodes that produced each dependency edge when locations become available.
            // TODO: Group related or overlapping cycles into a single diagnostic when multi-cycle reporting is implemented.

            diagnostics.Add(SemanticDiagnostics.Error(
                explanation.ToString().TrimEnd(),
                // The first object of the cycle is where it is shown (G-309e).
                graph.Nodes.TryGetValue(cycle[0], out var first) ? first.Source.Location : null,
                nameof(SemanticCycleExplanationPass)));
        }
    }

    private static IReadOnlyList<string[]> FindCycles(SemanticGraph graph)
    {
        // Stryker disable once statement : Execute passes the model's graph, which is never null
        ArgumentNullException.ThrowIfNull(graph);

        var visitState = new Dictionary<string, VisitState>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var stack = new Stack<string>();
        var cycles = new List<string[]>();
        var reportedCycles = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var key in graph.Nodes.Keys)
        {
            VisitNode(key, graph, visitState, stack, cycles, reportedCycles);
        }

        return cycles;
    }

    private static string[] BuildCyclePath(string startNode, SemanticGraph graph)
    {
        // Stryker disable once statement : the start is the first key of a cycle found, never blank
        ArgumentException.ThrowIfNullOrWhiteSpace(startNode);
        // Stryker disable once statement : Execute passes the model's graph, which is never null
        ArgumentNullException.ThrowIfNull(graph);

        // Stryker disable once block : a cycle is found among the graph's nodes, so its first node is always one
        if (!graph.Nodes.ContainsKey(startNode))
        {
            return [];
        }

        var path = new List<string> { startNode };
        // Stryker disable once initializer : the start is matched by the test for it before the visited set is asked, so leaving it out of the set changes nothing
        var visited = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer) { startNode };

        return TryBuildCyclePath(startNode, startNode, graph, visited, path, out var cycle)
            ? cycle
            : [];
    }

    private static string ExplainEdge(string from, string to, SemanticGraph graph)
    {
        // Stryker disable once statement : the two ends are keys of a cycle found, never blank
        ArgumentException.ThrowIfNullOrWhiteSpace(from);
        // Stryker disable once statement : the two ends are keys of a cycle found, never blank
        ArgumentException.ThrowIfNullOrWhiteSpace(to);
        // Stryker disable once statement : Execute passes the model's graph, which is never null
        ArgumentNullException.ThrowIfNull(graph);

        var fromLabel = FormatNodeLabel(from, graph);
        var toLabel = FormatNodeLabel(to, graph);

        if (!graph.Nodes.TryGetValue(from, out var fromNode) || !graph.Nodes.TryGetValue(to, out var toNode))
        {
            // Stryker disable once string : both ends of a cycle's edge are nodes of the graph, whose edges lead only to its nodes
            return $"{fromLabel} depends on {toLabel}.";
        }

        if (fromNode.Source.ResolvedTables.Any(reference => string.Equals(reference.Key, to, StringComparison.Ordinal)))
        {
            return $"{fromLabel} resolves table dependency on {toLabel}.";
        }

        if (fromNode.Source.ResolvedFunctions.Any(reference => string.Equals(reference.Key, to, StringComparison.Ordinal)))
        {
            return $"{fromLabel} resolves function dependency on {toLabel}.";
        }

        if (fromNode.Source.ResolvedTypes.Any(reference => string.Equals(reference.Key, to, StringComparison.Ordinal)))
        {
            return $"{fromLabel} resolves type dependency on {toLabel}.";
        }

        if (fromNode.Source.ReferencedTables.Any(reference => string.Equals(reference, to, StringComparison.Ordinal)))
        {
            return $"{fromLabel} references table {toLabel}.";
        }

        if (fromNode.Source.ReferencedFunctions.Any(reference => string.Equals(reference, to, StringComparison.Ordinal)))
        {
            return $"{fromLabel} references function {toLabel}.";
        }

        if (fromNode.Source.ReferencedTypes.Any(reference => string.Equals(reference, to, StringComparison.Ordinal)))
        {
            return $"{fromLabel} references type {toLabel}.";
        }

        return $"{fromLabel} depends on {toLabel} through a semantic graph edge from {fromNode.Kind} to {toNode.Kind}.";
    }

    private static void VisitNode(
        string key,
        SemanticGraph graph,
        IDictionary<string, VisitState> visitState,
        Stack<string> stack,
        ICollection<string[]> cycles,
        ISet<string> reportedCycles)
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
                ReportCycle(key, stack, cycles, reportedCycles);
            }

            return;
        }

        visitState[key] = VisitState.Visiting;
        stack.Push(key);

        if (graph.Edges.TryGetValue(key, out var dependencies))
        {
            foreach (var dependency in dependencies)
            {
                VisitNode(dependency, graph, visitState, stack, cycles, reportedCycles);
            }
        }

        stack.Pop();
        visitState[key] = VisitState.Visited;
    }

    private static void ReportCycle(
        string key,
        Stack<string> stack,
        ICollection<string[]> cycles,
        ISet<string> reportedCycles)
    {
        var path = stack.Reverse().ToArray();
        var cycleStart = Array.FindIndex(path, candidate => string.Equals(candidate, key, StringComparison.Ordinal));
        // Stryker disable once block,statement : a node being visited is always on the stack, so its index is never negative
        if (cycleStart < 0)
        {
            return;
        }

        var cycle = path[cycleStart..].Concat([key]).ToArray();
        var signature = CreateCycleSignature(cycle);
        // Stryker disable once block,statement : each edge back to a node being visited is met once, so no cycle is found twice
        if (!reportedCycles.Add(signature))
        {
            return;
        }

        cycles.Add(cycle);
    }

    private static bool TryBuildCyclePath(
        string current,
        string startNode,
        SemanticGraph graph,
        ISet<string> visited,
        List<string> path,
        out string[] cycle)
    {
        if (!graph.Edges.TryGetValue(current, out var dependencies))
        {
            cycle = [];
            return false;
        }

        foreach (var dependency in dependencies)
        {
            if (string.Equals(dependency, startNode, StringComparison.Ordinal))
            {
                cycle = [.. path, startNode];
                return true;
            }

            if (!visited.Add(dependency))
            {
                continue;
            }

            path.Add(dependency);

            if (TryBuildCyclePath(dependency, startNode, graph, visited, path, out cycle))
            {
                return true;
            }

            path.RemoveAt(path.Count - 1);
            // Stryker disable once statement : a node whose search failed reaches the start only through nodes still on the path while it was searched, and the search stops at the first path found, so marking it again changes no path found (checked on every graph of up to four nodes)
            visited.Remove(dependency);
        }

        cycle = [];
        return false;
    }

    private static string CreateCycleSignature(IReadOnlyList<string> cycle)
    {
        // Stryker disable once block,string : a cycle found has its first node twice, so it is never empty
        if (cycle.Count == 0)
        {
            return string.Empty;
        }

        // Stryker disable once arithmetic : with the closing node kept, the rotations of two different cycles still never read the same, since a cycle's start is its only node met twice
        var loop = cycle.Take(cycle.Count - 1).ToArray();
        // Stryker disable once block : an object's edge to itself is left out of the graph, so a cycle has at least two nodes
        if (loop.Length == 0)
        {
            return cycle[0];
        }

        // Stryker disable once string,linq : the keys of two different cycles never join into the same text without a separator, and the last rotation in order names a cycle as surely as the first, whichever node it starts at
        var rotations = Enumerable.Range(0, loop.Length)
            .Select(index => loop[index..].Concat(loop[..index]))
            .Select(parts => string.Join("->", parts))
            .OrderBy(static value => value, StringComparer.Ordinal)
            .ToArray();

        return rotations[0];
    }

    private static string FormatNodeLabel(string key, SemanticGraph graph)
    {
        // Stryker disable once block : a cycle is found among the graph's nodes, so every key it names is one
        if (!graph.Nodes.TryGetValue(key, out var node))
        {
            return key;
        }

        var displayName = string.IsNullOrWhiteSpace(node.Source.SchemaName)
            ? node.Source.Name
            : $"{node.Source.SchemaName}.{node.Source.Name}";

        return $"{node.Kind} {displayName}";
    }

    private enum VisitState
    {
        Visiting,
        Visited,
    }
}

// Implement the SemanticCyclePass for the semantic pipeline.
// This pass detects semantic-level cycles BEFORE dependency graph construction.
// It ensures that the semantic model is internally consistent and that no object
// depends (directly or indirectly) on itself.
//
// === Goals ===
// 1. Detect cycles among semantic objects using their ReferencedTables,
//    ReferencedColumns, ReferencedTypes, and ReferencedFunctions.
// 2. Surface cycles as SemanticDiagnostic errors (never throw exceptions).
// 3. Prepare the semantic model for DependencyGraph construction.
// 4. Keep the implementation lightweight — this is NOT the full dependency graph.
//
// === Requirements ===
// - Create a SemanticCyclePass class with:
//       void Execute(DatabaseModel model)
// - Build a simple directed graph of semantic nodes using their resolved references.
// - Perform DFS-based cycle detection:
//       - Track visited nodes
//       - Track recursion stack
//       - Report cycles when a node is revisited while in the recursion stack
// - Add diagnostics using SemanticDiagnostics.Error().
// - Leave TODO comments for deeper cycle detection once expression mapping expands.
//
// === Copilot Guidance ===
// Generate scaffolding and initial implementations.
// Focus on structure, not completeness.
// Leave TODO comments for deeper cycle logic.
// Begin by generating SemanticCyclePass.cs with an Execute() method and a DFS-based
// cycle detection helper.


namespace Hkmast.Semantics;

internal sealed class SemanticCyclePass
{
    public void Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        var nodes = model.GetAllNodes().ToDictionary(static node => node.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var edges = nodes.ToDictionary(
            static pair => pair.Key,
            pair => GetSemanticDependencies(pair.Value)
                .Where(reference => !string.IsNullOrWhiteSpace(reference))
                .Where(nodes.ContainsKey)
                .Where(reference => !string.Equals(reference, pair.Key, StringComparison.Ordinal))
                // A base type's support function refers to the type, which a shell stands in for (G-267).
                .Where(reference => !BaseTypeSupport.IsShellEdge(model, pair.Value, reference))
                // A function only a default calls is needed when the default is set, which publish can do after the function (G-484).
                .Where(reference => !DeferrableDefaults.IsDefaultEdge(model, pair.Value, reference))
                .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
                .ToArray(),
            Hkmast.Parser.SqlIdentifiers.NameComparer);

        var visitState = new Dictionary<string, VisitState>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var stack = new Stack<string>();
        var reportedCycles = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var key in nodes.Keys)
        {
            VisitNode(key, edges, visitState, stack, reportedCycles, diagnostics, key => SemanticPlaces.Find(model, key));
        }
    }

    private static IEnumerable<string> GetSemanticDependencies(ISemanticNode node)
    {
        foreach (var reference in node.ResolvedTables.Select(static table => table.Key))
        {
            yield return reference;
        }

        foreach (var reference in node.ResolvedFunctions.Select(static function => function.Key))
        {
            yield return reference;
        }

        foreach (var reference in node.ResolvedTypes.Select(static type => type.Key))
        {
            yield return reference;
        }

        foreach (var reference in node.ResolvedColumns
                     .Select(static column => TryResolveOwningTableKey(column.Key))
                     .OfType<string>())
        {
            yield return reference;
        }

        foreach (var reference in node.ReferencedTables)
        {
            yield return reference;
        }

        foreach (var reference in node.ReferencedFunctions)
        {
            yield return reference;
        }

        foreach (var reference in node.ReferencedTypes)
        {
            yield return reference;
        }

        foreach (var reference in node.ReferencedColumns
                     .Select(TryResolveOwningTableKey)
                     .OfType<string>())
        {
            yield return reference;
        }

        // TODO: Expand dependency extraction when expression mapping surfaces richer semantic edges for CASE, WINDOW, CTE, and subquery constructs.
        // TODO: Add deeper intra-object cycle detection once semantic nodes expose nested expression-to-expression dependency relationships.
    }

    private static string? TryResolveOwningTableKey(string reference)
    {
        // Stryker disable once block : a reference is never null, and a blank one has no dot, so the split below gives null for it too
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        // The owning table is the key without its last part; a name with a dot in it is quoted in a key (G-376).
        return Hkmast.Parser.SqlIdentifiers.TrySplitLastKeyPart(reference, out var owner, out _) ? owner : null;
    }

    private static void VisitNode(
        string key,
        IReadOnlyDictionary<string, string[]> edges,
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
            $"Semantic dependency cycle detected: {string.Join(" -> ", cycle)}.",
            // The first object of the cycle is where it is shown (G-309e).
            place(cycle[0]),
            nameof(SemanticCyclePass)));
    }

    private enum VisitState
    {
        Visiting,
        Visited,
    }
}

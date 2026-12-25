namespace Hkmast.Semantics;

internal sealed class ErrorRecoveryPass
{
    public void Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var diagnostics = CollectDiagnostics(model);
        model.RecoveryDiagnostics = diagnostics;

        var hasRecoveryDiagnostics = diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error);
        var recoveredNodeCount = 0;

        foreach (var node in model.GetAllNodes())
        {
            node.IsRecovered = false;
            node.HasErrors = false;

            var nodeDiagnostics = diagnostics
                .Where(diagnostic => MatchesNode(node, diagnostic))
                .ToArray();

            if (nodeDiagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error))
            {
                MarkInvalidObject(node, nodeDiagnostics[0].Message);
                // Stryker disable once statement,update : the count only feeds RecoveryActive, which an error among the diagnostics makes true already
                recoveredNodeCount++;
                // Stryker disable once statement : the node is marked recovered already, and the count only feeds RecoveryActive, which the error makes true
                continue;
            }

            if (RequiresPartialState(node))
            {
                ContinueWithPartialState(node);
                recoveredNodeCount++;
            }
        }

        model.RecoveryActive = hasRecoveryDiagnostics || recoveredNodeCount > 0;

        // TODO: Add savepoint-style rollback for isolated semantic sections once passes expose transactional boundaries.
        // TODO: Allow partial dependency graph construction when some nodes fail binding or cycle analysis.
        // TODO: Emit recovery-aware partial script generation warnings once deployment planning consumes recovery metadata.
        // TODO: Make semantic diffing recovery-aware so invalid nodes can be compared with degraded fidelity.
    }

    private static void MarkInvalidObject(ISemanticNode node, string message)
    {
        // Stryker disable once statement : the only caller passes a node of the model, never null
        ArgumentNullException.ThrowIfNull(node);
        // Stryker disable once statement : the only caller passes the message of a diagnostic MatchesNode matched, which is never blank
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        node.IsRecovered = true;
        node.HasErrors = true;
    }

    private static void ContinueWithPartialState(ISemanticNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        node.IsRecovered = true;
    }

    private static IReadOnlyList<SemanticDiagnostic> CollectDiagnostics(DatabaseModel model)
    {
        // Stryker disable once statement : the only caller has checked the model already
        ArgumentNullException.ThrowIfNull(model);

        return model.Diagnostics
            .Where(static diagnostic => diagnostic is not null)
            .OrderBy(static diagnostic => diagnostic.Severity)
            .ThenBy(static diagnostic => diagnostic.Source, StringComparer.Ordinal)
            .ThenBy(static diagnostic => diagnostic.Message, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool RequiresPartialState(ISemanticNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return HasPartialReferences(node.ReferencedTables, node.ResolvedTables)
            || HasPartialReferences(node.ReferencedColumns, node.ResolvedColumns)
            || HasPartialReferences(node.ReferencedTypes, node.ResolvedTypes)
            || HasPartialReferences(node.ReferencedFunctions, node.ResolvedFunctions);
    }

    private static bool HasPartialReferences<TNode>(IReadOnlyList<string> references, IReadOnlyList<TNode> resolved)
        where TNode : ISemanticNode
        // Stryker disable once equality : with no references, fewer resolved than none is false either way, so the first test only shortens it (comparing the counts the other way round is caught by ErrorRecoverySemanticsTests)
        => references.Count > 0 && resolved.Count < references.Count;

    private static bool MatchesNode(ISemanticNode node, SemanticDiagnostic diagnostic)
    {
        // Stryker disable once statement : the only caller passes a node of the model, never null
        ArgumentNullException.ThrowIfNull(node);
        // Stryker disable once statement : CollectDiagnostics leaves out a null diagnostic
        ArgumentNullException.ThrowIfNull(diagnostic);

        if (string.IsNullOrWhiteSpace(diagnostic.Message))
        {
            // Stryker disable once boolean : every diagnostic the passes make has a message, so this is never reached
            return false;
        }

        return diagnostic.Message.Contains($"'{DatabaseModel.ShownKey(node.Key)}'", StringComparison.OrdinalIgnoreCase)
            || diagnostic.Message.Contains($"'{node.Name}'", StringComparison.OrdinalIgnoreCase)
            || diagnostic.Message.Contains($"{node.Kind} '{DatabaseModel.ShownKey(node.Key)}'", StringComparison.OrdinalIgnoreCase)
            || diagnostic.Message.Contains($"{node.Kind} '{node.Name}'", StringComparison.OrdinalIgnoreCase);
    }
}

using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// A <c>GRANT</c> or <c>REVOKE</c> on routines named loosely, resolved as PostgreSQL resolves it once every file is declared, so the routine may sit in a different
/// file from the grant (the lookup is <see cref="RoutineNameLookup"/>, shared with <c>COMMENT ON</c>, G-427):
/// <list type="bullet">
/// <item>Without an argument list (<c>ON FUNCTION app.hook</c>, G-426): the schema's one routine of that kind and name, or the search path's when it has no schema either (G-503). <c>ON FUNCTION</c> looks among functions and
/// aggregates, <c>ON PROCEDURE</c> among procedures, <c>ON ROUTINE</c> among all three: two or more is an error (PostgreSQL's "is not unique"), and none, when the
/// project has a routine of that name of the other kind, is an error too ("could not find a function named").</item>
/// <item><c>ON ROUTINE</c> (G-429), with or without an argument list: the function, aggregate, or procedure it names, granted as that kind is (an aggregate as a
/// function), so it is the same grant as one written <c>ON FUNCTION</c> or <c>ON PROCEDURE</c>, and deployed and read back that way.</item>
/// </list>
/// A routine the project does not declare is a warning: its argument types (or, for <c>ON ROUTINE</c>, its kind) are not known, so the statement has to say them.
/// </summary>
internal static class GrantRoutineResolution
{
    /// <summary>Whether <paramref name="node"/> names a routine loosely, so it waits until every file is declared.</summary>
    public static bool NeedsResolution(GrantNode node)
        => node.Form == GrantForm.Object
            && (node.ObjectKind == "routine"
                || (node.ObjectKind is "function" or "procedure" && node.Targets.Any(static target => target.ArgumentTypes is null)));

    /// <summary>
    /// <paramref name="node"/> with each routine given the argument types of the routine it names, one statement per kind (an <c>ON ROUTINE</c> naming a function
    /// and a procedure is a grant on each); empty when a target cannot be resolved, after a diagnostic saying why (the statement is then not modeled, as one
    /// PostgreSQL refuses).
    /// </summary>
    public static IReadOnlyList<GrantNode> Resolve(GrantNode node, DatabaseModel model, ICollection<SemanticDiagnostic> diagnostics, SemanticLocation? location)
    {
        // Stryker disable once statement : the class is internal and its one caller, DeclarationPass, passes a node, its model, and its diagnostics, never null
        ArgumentNullException.ThrowIfNull(node);
        // Stryker disable once statement : the class is internal and its one caller, DeclarationPass, passes a node, its model, and its diagnostics, never null
        ArgumentNullException.ThrowIfNull(model);
        // Stryker disable once statement : the class is internal and its one caller, DeclarationPass, passes a node, its model, and its diagnostics, never null
        ArgumentNullException.ThrowIfNull(diagnostics);

        var byKind = new Dictionary<string, List<GrantTarget>>(StringComparer.Ordinal);
        foreach (var target in node.Targets)
        {
            if (Find(node, target, model, diagnostics, location) is not { } found)
            {
                return [];
            }

            var kind = node.ObjectKind == "routine" ? (found.Kind == "procedure" ? "procedure" : "function") : node.ObjectKind;
            if (!byKind.TryGetValue(kind, out var targets))
            {
                byKind[kind] = targets = [];
            }

            targets.Add(found.Target);
        }

        return byKind.Select(pair => node with { ObjectKind = pair.Key, Targets = pair.Value }).ToArray();
    }

    private static (GrantTarget Target, string Kind)? Find(GrantNode node, GrantTarget target, DatabaseModel model, ICollection<SemanticDiagnostic> diagnostics, SemanticLocation? location)
    {
        // Stryker disable once conditional : the search path qualifier gives every routine target its schema before it is resolved, so the name is always written qualified (the form that leaves the schema out is caught by GrantStatementMessageTests)
        var written = string.IsNullOrWhiteSpace(target.SchemaName) ? target.Name : $"{target.SchemaName}.{target.Name}";
        var statement = $"{(node.IsGrant ? "GRANT" : "REVOKE")} ... ON {node.ObjectKind.ToUpperInvariant()} {written}";

        if (target.ArgumentTypes is { } argumentTypes)
        {
            if (node.ObjectKind != "routine")
            {
                return (target, node.ObjectKind);
            }

            // ON ROUTINE with argument types: the routine of any kind with those types (the namespace has one at most).
            var signature = DatabaseModel.CanonicalArgumentTypeSignature(string.Join(", ", argumentTypes));
            var match = RoutineNameLookup.Named(model, target.SchemaName, target.Name)
                .FirstOrDefault(candidate => string.Equals(DatabaseModel.CanonicalArgumentTypeSignature(string.Join(", ", candidate.ArgumentTypes)), signature, StringComparison.Ordinal));
            if (match is not null)
            {
                // The types as written, as ON FUNCTION keeps them.
                return (target, match.Kind);
            }

            diagnostics.Add(SemanticDiagnostics.Warning(
                $"{statement}({string.Join(", ", argumentTypes)}) names no routine the project declares, so it is ignored: write ON FUNCTION or ON PROCEDURE to grant on a routine the project does not declare.",
                location,
                nameof(GrantRoutineResolution)));
            return null;
        }

        var path = RoutineNameLookup.PathFor(model, node, target.SchemaName, target.IsSchemaDefaulted);
        var result = RoutineNameLookup.FindWithoutArguments(model, node.ObjectKind, target.SchemaName, target.Name, path);
        if (result.Found is { } found)
        {
            return (target with { SchemaName = found.Node.SchemaName, ArgumentTypes = found.ArgumentTypes }, found.Kind);
        }

        var hint = node.ObjectKind switch
        {
            "function" => ", or ON PROCEDURE for a procedure",
            "procedure" => ", or ON FUNCTION for a function",
            _ => string.Empty,
        };
        diagnostics.Add(result.NameIsDeclared
            ? SemanticDiagnostics.Error($"{(node.IsGrant ? "GRANT" : "REVOKE")} ... ON {node.ObjectKind.ToUpperInvariant()} {RoutineNameLookup.Written(target.SchemaName, target.Name, path)}: {result.Problem}, so PostgreSQL refuses it. Write the argument types{hint}.", location, nameof(GrantRoutineResolution))
            : SemanticDiagnostics.Warning(
                $"{statement} names no {node.ObjectKind} the project declares, and has no argument list, so it is ignored: write the argument types ({written}(...)) to grant on a routine the project does not declare.",
                location,
                nameof(GrantRoutineResolution)));
        return null;
    }
}

using PgProj.Parser;

namespace PgProj.Semantics;

/// <summary>
/// A <c>GRANT</c> or <c>REVOKE</c> that names a function or procedure without an argument list (<c>ON FUNCTION app.hook</c>) means the schema's one routine of
/// that kind and name, as PostgreSQL resolves it (G-426; the lookup is <see cref="RoutineNameLookup"/>, shared with <c>COMMENT ON</c>, G-427). Run after every
/// file is declared, so the routine may sit in a different file from the grant. <c>ON FUNCTION</c> looks among functions and aggregates, <c>ON PROCEDURE</c>
/// among procedures: two or more is an error (PostgreSQL's "is not unique"), and none, when the project has a routine of that name of the other kind, is an
/// error too ("could not find a function named"). A name the project does not declare at all (a routine an extension makes) is a warning: its argument types
/// are not known, so the statement has to write them.
/// </summary>
internal static class GrantRoutineResolution
{
    /// <summary>Whether <paramref name="node"/> names a routine without an argument list, so it waits until every file is declared.</summary>
    public static bool NeedsResolution(GrantNode node)
        => node.Form == GrantForm.Object
            && node.ObjectKind is "function" or "procedure"
            && node.Targets.Any(static target => target.ArgumentTypes is null);

    /// <summary>
    /// <paramref name="node"/> with each routine written without an argument list given the argument types of the routine it names; null when a target
    /// cannot be resolved, after a diagnostic saying why (the statement is then not modeled, as one PostgreSQL refuses).
    /// </summary>
    public static GrantNode? Resolve(GrantNode node, DatabaseModel model, ICollection<SemanticDiagnostic> diagnostics, SemanticLocation? location)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var targets = new List<GrantTarget>(node.Targets.Count);
        foreach (var target in node.Targets)
        {
            if (target.ArgumentTypes is not null)
            {
                targets.Add(target);
                continue;
            }

            var result = RoutineNameLookup.FindWithoutArguments(model, node.ObjectKind, target.SchemaName, target.Name);
            if (result.Found is { } found)
            {
                targets.Add(target with { ArgumentTypes = found.ArgumentTypes });
                continue;
            }

            var written = string.IsNullOrWhiteSpace(target.SchemaName) ? target.Name : $"{target.SchemaName}.{target.Name}";
            var statement = $"{(node.IsGrant ? "GRANT" : "REVOKE")} ... ON {node.ObjectKind.ToUpperInvariant()} {written}";
            diagnostics.Add(result.NameIsDeclared
                ? SemanticDiagnostics.Error(
                    $"{statement}: {result.Problem}, so PostgreSQL refuses it. Write the argument types{(node.ObjectKind == "function" ? ", or ON PROCEDURE for a procedure" : ", or ON FUNCTION for a function")}.",
                    location,
                    nameof(GrantRoutineResolution))
                : SemanticDiagnostics.Warning(
                    $"{statement} names no {node.ObjectKind} the project declares, and has no argument list, so it is ignored: write the argument types ({written}(...)) to grant on a routine the project does not declare.",
                    location,
                    nameof(GrantRoutineResolution)));
            return null;
        }

        return node with { Targets = targets };
    }
}

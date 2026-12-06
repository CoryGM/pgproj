using PgProj.Parser;

namespace PgProj.Semantics;

/// <summary>
/// A <c>GRANT</c> or <c>REVOKE</c> that names a function or procedure without an argument list (<c>ON FUNCTION app.hook</c>) means the schema's one routine of
/// that name, as PostgreSQL resolves it (G-426). Run after every file is declared, so the routine may sit in a different file from the grant. Functions,
/// aggregates, and procedures share one namespace, so a name is resolved among all three, as PostgreSQL does: two or more is an error (PostgreSQL's
/// <c>42725</c>, "function name is not unique"), and one of the other kind (<c>ON FUNCTION</c> naming a procedure) is an error too. A name the project does
/// not declare (a routine an extension makes) is a warning: its argument types are not known, so the statement has to write them.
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

            var candidates = Candidates(model, target).Take(2).ToArray();
            var written = string.IsNullOrWhiteSpace(target.SchemaName) ? target.Name : $"{target.SchemaName}.{target.Name}";
            var statement = node.IsGrant ? "GRANT" : "REVOKE";
            switch (candidates.Length)
            {
                case 0:
                    diagnostics.Add(SemanticDiagnostics.Warning(
                        $"{statement} ... ON {node.ObjectKind.ToUpperInvariant()} {written} names no {node.ObjectKind} the project declares, and has no argument list, so it is ignored: write the argument types ({written}(...)) to grant on a routine the project does not declare.",
                        location,
                        nameof(GrantRoutineResolution)));
                    return null;

                case > 1:
                    diagnostics.Add(SemanticDiagnostics.Error(
                        $"{statement} ... ON {node.ObjectKind.ToUpperInvariant()} {written}: the name is not unique, and the statement has no argument list to choose one (PostgreSQL refuses it: function name \"{written}\" is not unique). Write the argument types.",
                        location,
                        nameof(GrantRoutineResolution)));
                    return null;
            }

            var (kind, argumentTypes) = candidates[0];
            if (!string.Equals(kind, node.ObjectKind, StringComparison.Ordinal))
            {
                diagnostics.Add(SemanticDiagnostics.Error(
                    $"{statement} ... ON {node.ObjectKind.ToUpperInvariant()} {written}: {written} is a {kind}, not a {node.ObjectKind} (PostgreSQL refuses it). Write ON {kind.ToUpperInvariant()}.",
                    location,
                    nameof(GrantRoutineResolution)));
                return null;
            }

            targets.Add(target with { ArgumentTypes = argumentTypes });
        }

        return node with { Targets = targets };
    }

    /// <summary>The project's routines named as <paramref name="target"/> is, each with the kind a grant names it by and its argument types as its grants key them.</summary>
    private static IEnumerable<(string Kind, IReadOnlyList<string> ArgumentTypes)> Candidates(DatabaseModel model, GrantTarget target)
    {
        bool Named(ISemanticNode candidate, string? schemaName, string name)
            => string.Equals(name, target.Name, StringComparison.Ordinal)
                && (target.SchemaName is null || string.Equals(schemaName, target.SchemaName, StringComparison.Ordinal));

        foreach (var function in model.Functions.Values.Where(function => Named(function, function.SchemaName, function.Name)).OrderBy(static function => function.Key, StringComparer.Ordinal))
        {
            yield return ("function", Arguments(function.Signature));
        }

        // An aggregate is granted on as a function (G-369): its argument types, without VARIADIC.
        foreach (var aggregate in model.Aggregates.Values.Where(aggregate => Named(aggregate, aggregate.SchemaName, aggregate.Name)).OrderBy(static aggregate => aggregate.Key, StringComparer.Ordinal))
        {
            yield return ("function", aggregate.Arguments
                .Select(static argument => argument.StartsWith("VARIADIC ", StringComparison.OrdinalIgnoreCase) ? argument["VARIADIC ".Length..].Trim() : argument)
                .ToArray());
        }

        foreach (var procedure in model.Procedures.Values.Where(procedure => Named(procedure, procedure.SchemaName, procedure.Name)).OrderBy(static procedure => procedure.Key, StringComparer.Ordinal))
        {
            yield return ("procedure", Arguments(procedure.Signature));
        }
    }

    private static IReadOnlyList<string> Arguments(RoutineSignature? signature)
        => signature is null
            ? []
            : signature.Parameters.Where(static parameter => parameter.IsArgument).Select(static parameter => parameter.DataType ?? string.Empty).ToArray();
}

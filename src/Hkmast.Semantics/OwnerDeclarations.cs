using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Turns the owners a project states (<see cref="OwnerNode"/>) into <see cref="OwnerDefinition"/>s (G-146). Run after every file is declared, so an
/// <c>ALTER ... OWNER TO</c> may sit in a different file from the object it names. An owner for an object the project does not declare is a warning and
/// is ignored: there is nothing to set it on, and a typo should be seen.
/// </summary>
internal static class OwnerDeclarations
{
    /// <summary>What an owner statement names, once found in the model.</summary>
    private sealed record Target(string Kind, string Key, string? SchemaName, string Name, ISemanticNode? Node);

    public static void Declare(IReadOnlyList<SqlSyntaxTree> trees, DatabaseModel model)
    {
        // Stryker disable once statement : the class is internal and its one caller, DeclarationPass, passes the trees and the model it is building, never null
        ArgumentNullException.ThrowIfNull(trees);
        // Stryker disable once statement : the class is internal and its one caller, DeclarationPass, passes the trees and the model it is building, never null
        ArgumentNullException.ThrowIfNull(model);

        if (model.Owners is not IDictionary<string, OwnerDefinition> owners || model.Diagnostics is not List<SemanticDiagnostic> diagnostics)
        {
            // Stryker disable once string : DeclarationPass always builds the model with mutable collections, so this message is never shown
            throw new InvalidOperationException($"{nameof(DatabaseModel)}.{nameof(DatabaseModel.Owners)} must be backed by a mutable dictionary during declaration.");
        }

        foreach (var tree in trees)
        {
            foreach (var node in tree.Owners)
            {
                if (string.IsNullOrWhiteSpace(node.OwnerRole))
                {
                    continue;
                }

                // The OWNER TO statement's place (G-309e); a file-only place for a model with no ranges.
                var location = SemanticLocation.Of(tree.FilePath, node.Range) ?? new SemanticLocation(tree.FilePath, null);
                RoutineNameLookup.Match? routine = null;
                if (node is { ObjectKind: "Function" or "Procedure", ArgumentTypes: null, ObjectName: { } routineName })
                {
                    // Named without argument types: the one routine of the name, found as for a comment or a grant (G-503).
                    var kind = node.ObjectKind.ToLowerInvariant();
                    var path = RoutineNameLookup.PathFor(model, node, node.SchemaName, node.IsSchemaDefaulted);
                    var result = RoutineNameLookup.FindWithoutArguments(model, kind, node.SchemaName, routineName, path);
                    if (result is { Found: null, NameIsDeclared: true })
                    {
                        diagnostics.Add(SemanticDiagnostics.Error(
                            $"ALTER {node.ObjectKind.ToUpperInvariant()} {RoutineNameLookup.Written(node.SchemaName, routineName, path)} OWNER TO {node.OwnerRole}: {result.Problem}, so PostgreSQL refuses it. Write the argument types, or ALTER {(kind == "function" ? "PROCEDURE for a procedure" : "FUNCTION for a function")}.",
                            location,
                            nameof(OwnerDeclarations)));
                        continue;
                    }

                    routine = result.Found;
                }

                var target = routine is null ? Resolve(model, node) : new Target(routine.Kind, routine.Node.Key, routine.Node.SchemaName, routine.Node.Name, routine.Node);
                if (target is null && DeclaredOverloads(model, node) is { Count: > 0 } overloads)
                {
                    // PostgreSQL finds a routine by its exact argument types, a quoted type's case included (G-481): a routine the project declares under
                    // that name, with none of these argument types, is refused, so the owner is never set. A routine the project does not declare at all
                    // is the warning below, as for every kind (an extension may make it).
                    diagnostics.Add(SemanticDiagnostics.Error(
                        $"{Describe(node)}({string.Join(", ", node.ArgumentTypes!)}) OWNER TO {node.OwnerRole}: the project declares {node.ObjectName} only as {string.Join(", ", overloads)}, and PostgreSQL finds a routine by its exact argument types, so it would refuse the statement.",
                        location,
                        nameof(OwnerDeclarations)));
                    continue;
                }

                if (target is null)
                {
                    diagnostics.Add(SemanticDiagnostics.Warning(
                        $"{Describe(node)} OWNER TO {node.OwnerRole}: the project does not declare it, so the owner is ignored.",
                        location,
                        nameof(OwnerDeclarations)));
                    continue;
                }

                var key = OwnerKeys.Create(target.Kind, target.Key);
                if (owners.TryGetValue(key, out var existing) && !string.Equals(existing.OwnerRole, node.OwnerRole, StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(SemanticDiagnostics.Warning(
                        $"The owner of {Describe(node)} is stated twice ({existing.OwnerRole} and {node.OwnerRole}); the last one is used.",
                        location,
                        nameof(OwnerDeclarations)));
                }

                owners[key] = new OwnerDefinition(key, $"{target.Kind} {target.Key}")
                {
                    SchemaName = target.SchemaName,
                    ObjectKind = target.Kind,
                    ObjectKey = target.Key,
                    ObjectName = target.Name,
                    OwnerRole = node.OwnerRole,
                    Target = target.Node,
                    DeclarationNode = node,
                };
            }
        }
    }

    private static Target? Resolve(DatabaseModel model, OwnerNode node)
    {
        var name = node.ObjectName;
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        switch (node.ObjectKind)
        {
            case "Schema":
                // A schema is not a node of the model: it exists when the project says so, and its key is its name.
                return new Target("schema", name.Trim(), null, name.Trim(), null);

            case "Table":
                return model.Tables.TryGetValue(DatabaseModel.CreateKey(node.SchemaName, name), out var table)
                    ? new Target("table", table.Key, table.SchemaName, table.Name, table)
                    : null;

            case "View" or "MaterializedView":
                return model.Views.TryGetValue(DatabaseModel.CreateKey(node.SchemaName, name), out var view)
                    ? new Target(view.IsMaterialized ? "materialized view" : "view", view.Key, view.SchemaName, view.Name, view)
                    : null;

            case "Sequence":
                return model.Sequences.TryGetValue(DatabaseModel.CreateKey(node.SchemaName, name), out var sequence)
                    ? new Target("sequence", sequence.Key, sequence.SchemaName, sequence.Name, sequence)
                    : null;

            case "Function":
                return FindRoutine(model.Functions, node) is { } function
                    ? new Target("function", function.Key, function.SchemaName, function.Name, function)
                    : null;

            case "Procedure":
                return FindRoutine(model.Procedures, node) is { } procedure
                    ? new Target("procedure", procedure.Key, procedure.SchemaName, procedure.Name, procedure)
                    : null;

            case "Aggregate":
                return FindRoutine(model.Aggregates, node) is { } aggregate
                    ? new Target("aggregate", aggregate.Key, aggregate.SchemaName, aggregate.Name, aggregate)
                    : null;

            case "Operator":
                return model.Operators.TryGetValue(OperatorNames.CreateKey(node.SchemaName, name, node.LeftType, node.RightType), out var @operator)
                    ? new Target("operator", @operator.Key, @operator.SchemaName, @operator.Name, @operator)
                    : null;

            case "Type" or "Domain":
                // An extension is modeled as a type but has no owner of its own to set.
                return model.Types.TryGetValue(DatabaseModel.CreateKey(node.SchemaName, name), out var type)
                    && !string.Equals(
                        type.TypeKind,
                        // Stryker disable once string : unreachable: an extension's entry has no schema, and the type an ALTER TYPE names always has one (the parser defaults it), so the lookup never finds an extension
                        "extension",
                        StringComparison.OrdinalIgnoreCase)
                        ? new Target(string.Equals(type.TypeKind, "domain", StringComparison.OrdinalIgnoreCase) ? "domain" : "type", type.Key, type.SchemaName, type.Name, type)
                        : null;

            case "EventTrigger":
                return model.EventTriggers.TryGetValue(DatabaseModel.CreateEventTriggerKey(name), out var eventTrigger)
                    ? new Target("event trigger", eventTrigger.Key, null, eventTrigger.Name, eventTrigger)
                    : null;

            case "Publication":
                return model.Publications.TryGetValue(PublicationOptions.CreateKey(name), out var publication)
                    ? new Target("publication", publication.Key, null, publication.Name, publication)
                    : null;

            // A foreign data wrapper or server (G-132); a wrapper's owner must be a superuser.
            case "ForeignDataWrapper":
                return model.ForeignDataWrappers.TryGetValue(ForeignDataKeys.Wrapper(name), out var wrapper)
                    ? new Target("foreign data wrapper", wrapper.Key, null, wrapper.Name, wrapper)
                    : null;

            case "ForeignServer":
                return model.ForeignServers.TryGetValue(ForeignDataKeys.Server(name), out var server)
                    ? new Target("server", server.Key, null, server.Name, server)
                    : null;

            case "Collation":
                return model.Collations.TryGetValue(DatabaseModel.CreateCollationKey(node.SchemaName, name), out var collation)
                    ? new Target("collation", collation.Key, collation.SchemaName, collation.Name, collation)
                    : null;

            case "Statistics":
                return model.Statistics.TryGetValue(DatabaseModel.CreateStatisticsKey(node.SchemaName, name), out var statistics)
                    ? new Target("statistics", statistics.Key, statistics.SchemaName, statistics.Name, statistics)
                    : null;

            case "TextSearchDictionary":
                return model.TextSearchDictionaries.TryGetValue(DatabaseModel.CreateTextSearchDictionaryKey(node.SchemaName, name), out var dictionary)
                    ? new Target("text search dictionary", dictionary.Key, dictionary.SchemaName, dictionary.Name, dictionary)
                    : null;

            case "TextSearchConfiguration":
                return model.TextSearchConfigurations.TryGetValue(DatabaseModel.CreateTextSearchConfigurationKey(node.SchemaName, name), out var configuration)
                    ? new Target("text search configuration", configuration.Key, configuration.SchemaName, configuration.Name, configuration)
                    : null;

            default:
                return null;
        }
    }

    /// <summary>
    /// The routine an owner statement names with an argument list: the overload with those types (compared as types are everywhere, <c>int</c> and
    /// <c>pg_catalog.int4</c> being one). One named without a list is found by <see cref="RoutineNameLookup"/>.
    /// </summary>
    private static TDefinition? FindRoutine<TDefinition>(IReadOnlyDictionary<string, TDefinition> definitions, OwnerNode node)
        where TDefinition : class, ISemanticNode
    {
        if (node.ArgumentTypes is not { } types)
        {
            return null;
        }

        // The key holds the canonical argument types, so this is the exact match PostgreSQL makes. There is no looser one: a quoted type's case is part of
        // its name (G-206), and a match that ignored it set the owner on a routine the statement does not name (G-481).
        return definitions.TryGetValue(DatabaseModel.CreateRoutineKey(node.SchemaName, node.ObjectName!, string.Join(", ", types)), out var exact) ? exact : null;
    }

    /// <summary>
    /// The keys of the routines of the statement's kind the project declares under its name, when it names argument types that <see cref="Resolve"/> found no
    /// routine for; empty otherwise.
    /// </summary>
    private static IReadOnlyList<string> DeclaredOverloads(DatabaseModel model, OwnerNode node)
    {
        if (node.ArgumentTypes is null)
        {
            return [];
        }

        IEnumerable<ISemanticNode> routines = node.ObjectKind switch
        {
            "Function" => model.Functions.Values,
            "Procedure" => model.Procedures.Values,
            "Aggregate" => model.Aggregates.Values,
            _ => [],
        };
        return routines
            .Where(routine => string.Equals(routine.Name, node.ObjectName, StringComparison.Ordinal)
                && (node.SchemaName is null || string.Equals(routine.SchemaName, node.SchemaName, StringComparison.Ordinal)))
            .Select(static routine => routine.Key)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static string Describe(OwnerNode node)
    {
        var kind = node.ObjectKind switch
        {
            "MaterializedView" => "MATERIALIZED VIEW",
            "EventTrigger" => "EVENT TRIGGER",
            "TextSearchDictionary" => "TEXT SEARCH DICTIONARY",
            "TextSearchConfiguration" => "TEXT SEARCH CONFIGURATION",
            var other => other.ToUpperInvariant(),
        };
        return $"ALTER {kind} {(string.IsNullOrWhiteSpace(node.SchemaName) ? string.Empty : node.SchemaName + ".")}{node.ObjectName}";
    }
}

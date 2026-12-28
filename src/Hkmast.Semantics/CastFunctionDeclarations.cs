using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// The function of a <c>CREATE CAST</c> written without an argument list (<c>WITH FUNCTION app.f</c>, G-504), found once every file is declared, so it may be in a different file
/// from the cast: the schema's one function of that name, or the search path's when it has no schema either (<see cref="RoutineNameLookup"/>). The cast is then the one that
/// writes the function's schema and argument types. Two functions of the name, or only a procedure, is an error, as PostgreSQL refuses it. A function the project does not declare
/// (an extension's) stays without argument types, for PostgreSQL to find.
/// </summary>
internal static class CastFunctionDeclarations
{
    public static void Apply(DatabaseModel model, IDictionary<string, CastDefinition> casts, ICollection<SemanticDiagnostic> diagnostics)
    {
        foreach (var (key, cast) in casts.ToArray())
        {
            if (cast is not { FunctionArgumentsUnspecified: true, FunctionName: { } written, DeclarationNode: { } node })
            {
                continue;
            }

            var parts = SqlIdentifiers.SplitKey(written);
            var name = parts[^1];
            var schema = parts.Count > 1 ? parts[^2] : null;
            var path = RoutineNameLookup.PathFor(model, node, schema, isSchemaDefaulted: schema is null);
            var result = RoutineNameLookup.FindWithoutArguments(model, "function", schema, name, path);
            if (result.Found is { } found)
            {
                var function = SqlIdentifiers.JoinKey([found.Node.SchemaName ?? DefaultSchema.Name, name]);
                casts[key] = cast with
                {
                    FunctionName = function,
                    FunctionArguments = found.ArgumentTypes,
                    FunctionArgumentsUnspecified = false,
                    ReferencedFunctions = [function],
                };
            }
            else if (result.NameIsDeclared)
            {
                // Said here, so not as a missing function too.
                casts[key] = cast with { ReferencedFunctions = [] };
                diagnostics.Add(SemanticDiagnostics.Error(
                    $"CREATE CAST ({cast.Name}) WITH FUNCTION {RoutineNameLookup.Written(schema, name, path)}: {result.Problem}, so PostgreSQL refuses it. Write the function's argument types.",
                    cast.Location,
                    nameof(CastFunctionDeclarations)));
            }
        }
    }
}

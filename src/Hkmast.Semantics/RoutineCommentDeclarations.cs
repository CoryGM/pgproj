using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// <c>COMMENT ON FUNCTION</c>, <c>COMMENT ON PROCEDURE</c> (G-427), <c>COMMENT ON AGGREGATE</c> (G-428) and <c>COMMENT ON ROUTINE</c> (G-429, any of the three), applied
/// after every file is declared, so the comment may sit in a different file from the routine, before it or after. The routine is the one PostgreSQL picks:
/// <list type="bullet">
/// <item>Without an argument list (<c>COMMENT ON FUNCTION app.f</c>): the schema's one routine of that kind and name, or the search path's when it has no schema either (<see cref="RoutineNameLookup"/>). Two of
/// that kind, or only one of the other kind, is an error, as PostgreSQL refuses it.</item>
/// <item>With one (<c>app.f(integer)</c>, or <c>app.f()</c> for the routine with no arguments): the routine of that kind with those argument types, and no other.
/// A procedure named <c>ON FUNCTION</c> with its argument types (or a function <c>ON PROCEDURE</c> or <c>ON AGGREGATE</c>) is an error, PostgreSQL's "is not a
/// function". <c>COMMENT ON AGGREGATE</c> always has one (<c>(*)</c> is none), its types flattened as PostgreSQL looks them up.</item>
/// </list>
/// <c>ON FUNCTION</c> finds an aggregate too, as in PostgreSQL. A routine the project does not declare is a warning and the comment is ignored (it may be an
/// extension's, which the project does not model).
/// </summary>
internal static class RoutineCommentDeclarations
{
    public static void Apply(IReadOnlyList<SqlSyntaxTree> trees, DatabaseModel model)
    {
        // Stryker disable once Statement : internal; DeclarationPass always passes its trees
        ArgumentNullException.ThrowIfNull(trees);
        // Stryker disable once Statement : internal; DeclarationPass always passes its model
        ArgumentNullException.ThrowIfNull(model);

        if (model.Functions is not IDictionary<string, FunctionDefinition> functions
            || model.Procedures is not IDictionary<string, ProcedureDefinition> procedures
            || model.Aggregates is not IDictionary<string, AggregateDefinition> aggregates
            || model.Diagnostics is not List<SemanticDiagnostic> diagnostics)
        {
            // Stryker disable once String : the declaration pass always passes a model backed by mutable collections, so this is never thrown (unreached)
            throw new InvalidOperationException($"{nameof(DatabaseModel)} must be backed by mutable collections during declaration.");
        }

        foreach (var tree in trees)
        {
            foreach (var node in tree.ObjectComments.Where(static node => node.ObjectKind is "Function" or "Procedure" or "Aggregate" or "Routine"))
            {
                var location = SemanticLocation.Of(tree.FilePath, node.Range) ?? new SemanticLocation(tree.FilePath, null);
                var kind = node.ObjectKind.ToLowerInvariant();
                // Stryker disable once String : a routine comment always names its routine, so the fallback is never taken
                var name = node.TableName ?? string.Empty;
                // Stryker disable once Conditional : the search path qualifier gives every comment's routine a schema, so the unqualified branch is never taken
                var written = string.IsNullOrWhiteSpace(node.SchemaName) ? name : $"{node.SchemaName}.{name}";
                var statement = $"COMMENT ON {kind.ToUpperInvariant()} {written}";

                RoutineNameLookup.Match? found;
                if (node.ArgumentsUnspecified)
                {
                    var path = RoutineNameLookup.PathFor(model, node, node.SchemaName, node.IsSchemaDefaulted);
                    var result = RoutineNameLookup.FindWithoutArguments(model, kind, node.SchemaName, name, path);
                    found = result.Found;
                    if (found is null)
                    {
                        diagnostics.Add(result.NameIsDeclared
                            ? SemanticDiagnostics.Error($"COMMENT ON {kind.ToUpperInvariant()} {RoutineNameLookup.Written(node.SchemaName, name, path)}: {result.Problem}, so PostgreSQL refuses it. Write the argument types{kind switch { "function" => ", or COMMENT ON PROCEDURE for a procedure", "procedure" => ", or COMMENT ON FUNCTION for a function", _ => string.Empty }}.", location, nameof(RoutineCommentDeclarations))
                            : NotDeclared(statement, location));
                        continue;
                    }
                }
                else
                {
                    var signature = DatabaseModel.CanonicalArgumentTypeSignature(node.ArgumentTypeSignature ?? string.Empty);
                    var withSignature = RoutineNameLookup.Named(model, node.SchemaName, name)
                        .Where(match => string.Equals(DatabaseModel.CanonicalArgumentTypeSignature(SignatureOf(match)), signature, StringComparison.Ordinal))
                        .ToArray();
                    found = withSignature.FirstOrDefault(match => RoutineNameLookup.Accepts(kind, match.Kind));
                    if (found is null)
                    {
                        var shown = $"{written}({node.ArgumentTypeSignature})";
                        diagnostics.Add(withSignature.Length > 0
                            ? SemanticDiagnostics.Error($"COMMENT ON {kind.ToUpperInvariant()} {shown}: {shown} is not {(kind == "aggregate" ? "an" : "a")} {kind}, so PostgreSQL refuses it. Write COMMENT ON {withSignature[0].Kind.ToUpperInvariant()}.", location, nameof(RoutineCommentDeclarations))
                            : NotDeclared($"COMMENT ON {kind.ToUpperInvariant()} {shown}", location));
                        continue;
                    }
                }

                switch (found.Node)
                {
                    case FunctionDefinition function:
                        functions[function.Key] = functions[function.Key] with { Comment = node.CommentText };
                        break;
                    case ProcedureDefinition procedure:
                        procedures[procedure.Key] = procedures[procedure.Key] with { Comment = node.CommentText };
                        break;
                    case AggregateDefinition aggregate:
                        aggregates[aggregate.Key] = aggregates[aggregate.Key] with { Comment = node.CommentText };
                        break;
                }
            }
        }
    }

    private static SemanticDiagnostic NotDeclared(string statement, SemanticLocation location)
        => SemanticDiagnostics.Warning($"{statement}: the project does not declare it, so the comment is ignored.", location, nameof(RoutineCommentDeclarations));

    /// <summary>A routine's argument types as a comment's signature is compared with them.</summary>
    private static string SignatureOf(RoutineNameLookup.Match match)
        => match.Node switch
        {
            // Stryker disable once String : a routine read from SQL always has a signature (the parser always builds one)
            FunctionDefinition function => function.Signature?.RenderArgumentTypeSignature() ?? string.Empty,
            // Stryker disable once String : a routine read from SQL always has a signature (the parser always builds one)
            ProcedureDefinition procedure => procedure.Signature?.RenderArgumentTypeSignature() ?? string.Empty,
            _ => string.Join(", ", match.ArgumentTypes),
        };
}

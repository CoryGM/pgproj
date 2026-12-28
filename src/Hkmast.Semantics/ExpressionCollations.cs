using System.Text.Json;
using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// The collations an object's expressions name with <c>COLLATE</c> (G-353): index keys and predicates, <c>CHECK</c> and exclusion constraints, column defaults
/// and generation expressions, a view's or rule's query, a SQL routine's body, a domain's checks, a policy's expressions, a trigger's <c>WHEN</c>, a
/// statistics object's expressions, and a publication's row filters. PostgreSQL resolves each when the object is created, so the object is created after a
/// project collation it names and dropped before it. Each name is read from the expression's parse tree, as written (<c>ci</c> or <c>app.ci</c>), anywhere in
/// it (a subquery's <c>COLLATE</c> needs the collation too); a name outside an expression (a column's <c>COLLATE</c>, an index key's after its parentheses) is
/// read where it is declared, as before.
/// </summary>
public static class ExpressionCollations
{
    /// <summary>The collation names the node's expressions name, in no particular order; empty for a node with none or without a declaration.</summary>
    public static IReadOnlyList<string> Of(ISemanticNode node)
    {
        ArgumentNullException.ThrowIfNull(node);

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tree in TreesOf(node))
        {
            Collect(tree, names);
        }

        return [.. names];
    }

    private static IEnumerable<string?> TreesOf(ISemanticNode node)
        => node switch
        {
            // Stryker disable once linq : the names are gathered into a set and returned in no particular order (the caller adds them to a set of its own), so the order the trees are read in changes nothing
            IndexDefinition { DeclarationNode: { } index } => index.KeyElements.Select(static key => key.ExpressionAst).Append(index.PredicateAst),
            // Stryker disable once linq : the names are gathered into a set and returned in no particular order (the caller adds them to a set of its own), so the order the trees are read in changes nothing
            ConstraintDefinition { DeclarationNode: { } constraint } => constraint.ExclusionElements.Select(static element => element.ExpressionAst)
                .Append(constraint.CheckExpressionAst)
                .Append(constraint.ExclusionPredicateAst),
            TableDefinition table => table.Columns
                .Select(static column => column.DeclarationNode)
                .OfType<ColumnNode>()
                .SelectMany(static column => new[] { column.DefaultExpressionAst, column.GeneratedExpressionAst })
                .Concat(table.DeclarationNode is TableNode declared ? declared.InheritedColumnDefaults.Select(static inherited => inherited.ExpressionAst) : [])
                // A partition key written as an expression (G-371); a plain column's COLLATE is read where it is declared.
                .Concat(table.PartitionKeyElements.Select(static element => element.ExpressionAst)),
            ViewDefinition { DeclarationNode: ViewNode view } => [view.QueryAst],
            RuleDefinition { DeclarationNode: RuleNode rule } => [rule.QueryAst],
            // A parameter's DEFAULT is resolved when the routine is created too (G-370).
            // Stryker disable once linq : the names are gathered into a set and returned in no particular order (the caller adds them to a set of its own), so the order the trees are read in changes nothing
            FunctionDefinition { DeclarationNode: FunctionNode function } => ParameterDefaults(function.Signature).Append(function.BodyAst),
            // Stryker disable once linq : the names are gathered into a set and returned in no particular order (the caller adds them to a set of its own), so the order the trees are read in changes nothing
            ProcedureDefinition { DeclarationNode: ProcedureNode procedure } => ParameterDefaults(procedure.Signature).Append(procedure.BodyAst),
            // Stryker disable once linq : the names are gathered into a set and returned in no particular order (the caller adds them to a set of its own), so the order the trees are read in changes nothing
            TypeDefinition type => type.DomainCheckConstraints.Select(static check => check.ExpressionAst).Append(type.DomainDefaultExpressionAst),
            PolicyDefinition { DeclarationNode: PolicyNode policy } => [policy.UsingExpressionAst, policy.WithCheckExpressionAst],
            TriggerDefinition { DeclarationNode: TriggerNode trigger } => [trigger.WhenConditionAst],
            StatisticsDefinition { DeclarationNode: StatisticsNode statistics } => statistics.Elements.Select(static element => element.ExpressionAst),
            PublicationDefinition { DeclarationNode: PublicationNode publication } => publication.Tables.Select(static table => table.FilterAst),
            _ => [],
        };

    private static IEnumerable<string?> ParameterDefaults(RoutineSignature? signature)
        => signature?.Parameters.Select(static parameter => parameter.DefaultExpressionAst) ?? [];

    private static void Collect(string? tree, HashSet<string> names)
    {
        if (string.IsNullOrWhiteSpace(tree))
        {
            return;
        }

        JsonDocument document;
        try
        {
            document = PgQueryJson.Parse(tree);
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            Walk(document.RootElement, names);
        }
    }

    private static void Walk(JsonElement element, HashSet<string> names)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, names);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("CollateClause") && Name(property.Value) is { } name)
                    {
                        names.Add(name);
                    }

                    Walk(property.Value, names);
                }

                break;
        }
    }

    private static string? Name(JsonElement clause)
    {
        // Stryker disable once logical : pg_query always writes a CollateClause's collname as a list, so it is never present and of another kind
        if (!clause.TryGetProperty("collname", out var parts) || parts.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var written = new List<string>();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("String", out var text) && text.TryGetProperty("sval", out var value) && value.GetString() is { Length: > 0 } name)
            {
                written.Add(name);
            }
        }

        return written.Count == 0 ? null : string.Join('.', written);
    }
}

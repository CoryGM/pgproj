namespace Hkmast.Semantics;

/// <summary>
/// Reports a sequence named in a string literal that PostgreSQL cannot find (G-386). <c>nextval('q')</c>, <c>currval</c>, <c>setval</c> and a <c>'q'::regclass</c>
/// literal are resolved when the statement holding them is created: a qualified name in its schema, an unqualified one in the first schema of the search path that has
/// it (and nowhere else: the object's own schema is not looked in, unless the object is an element of <c>CREATE SCHEMA</c> that schema, which PostgreSQL puts first
/// on the path, G-415). A name that is not found is "references missing sequence" (or "relation", for a <c>::regclass</c>
/// literal, which may name any relation), with the severity of any other missing reference (<see cref="SchemaScopeSeverity"/>): a warning without the project's
/// <c>schemas</c>, an error with them unless the name is qualified to a schema outside them. A SQL routine's body is read, a PL/pgSQL body is not (PostgreSQL resolves it only
/// when it runs). The text is read as the dependency graph reads it (<see cref="ObjectNameLiterals"/>), so what orders a publish and what is reported are one reading.
/// </summary>
internal static class SequenceLiteralCheck
{
    public static IEnumerable<SemanticDiagnostic> Check(DatabaseModel model)
    {
        // Stryker disable once Statement : internal; the binder always passes its model
        ArgumentNullException.ThrowIfNull(model);

        foreach (var table in model.Tables.Values)
        {
            foreach (var column in table.Columns)
            {
                foreach (var diagnostic in CheckTexts(model, column, [column.RawDefaultExpression, column.GeneratedExpression], table.Location))
                {
                    yield return diagnostic;
                }
            }

            foreach (var diagnostic in CheckTexts(model, table, table.PartitionKeyElements.Select(static element => element.RawExpression)))
            {
                yield return diagnostic;
            }
        }

        foreach (var node in Owners(model))
        {
            foreach (var diagnostic in CheckTexts(model, node, TextsOf(node)))
            {
                yield return diagnostic;
            }
        }
    }

    private static IEnumerable<ISemanticNode> Owners(DatabaseModel model)
        => model.Views.Values.Cast<ISemanticNode>()
            .Concat(model.Indexes.Values)
            .Concat(model.Constraints.Values)
            .Concat(model.Types.Values)
            .Concat(model.Triggers.Values)
            .Concat(model.Policies.Values)
            .Concat(model.Rules.Values)
            .Concat(model.Statistics.Values)
            .Concat(model.Functions.Values)
            .Concat(model.Procedures.Values);

    private static IEnumerable<string?> TextsOf(ISemanticNode node)
        => node switch
        {
            ViewDefinition view => [view.RawBodyExpression],
            IndexDefinition index => index.KeyElements.Select(static element => element.RawExpression).Append(index.RawPredicateExpression),
            ConstraintDefinition constraint => [constraint.RawCheckExpression, constraint.RawExclusionPredicateExpression, .. constraint.ExclusionElements.Select(static element => element.RawExpression)],
            TypeDefinition type => type.DomainCheckConstraints.Select(static check => (string?)check.RawExpression).Append(type.DomainRawDefaultExpression),
            TriggerDefinition trigger => [trigger.RawWhenCondition],
            PolicyDefinition policy => [policy.RawUsingExpression, policy.RawWithCheckExpression],
            RuleDefinition rule => [rule.RawDefinition],
            StatisticsDefinition statistics => statistics.Elements.Select(static element => element.RawExpression),
            FunctionDefinition function => RoutineTexts(function.Signature, function.Language, function.RawBody),
            ProcedureDefinition procedure => RoutineTexts(procedure.Signature, procedure.Language, procedure.RawBody),
            _ => [],
        };

    // A parameter's default is resolved when the routine is created, whatever its language; the body only when it is SQL.
    private static IEnumerable<string?> RoutineTexts(Hkmast.Parser.RoutineSignature? signature, string? language, string? rawBody)
    {
        foreach (var parameter in signature?.Parameters ?? [])
        {
            yield return parameter.DefaultExpression;
        }

        if (string.Equals(language?.Trim(), "sql", StringComparison.OrdinalIgnoreCase))
        {
            yield return rawBody;
        }
    }

    private static IEnumerable<SemanticDiagnostic> CheckTexts(DatabaseModel model, ISemanticNode owner, IEnumerable<string?> texts, SemanticLocation? fallbackLocation = null)
    {
        var reported = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        // An element of CREATE SCHEMA s finds the name in s first (G-415).
        var path = model.SearchPathFor(owner);
        foreach (var text in texts)
        {
            foreach (var name in ObjectNameLiterals.SequenceCalls(text))
            {
                if (string.IsNullOrWhiteSpace(name) && reported.Add(name))
                {
                    // nextval(''): PostgreSQL refuses an empty name with invalid name syntax (G-485). It was skipped as nothing to look for.
                    yield return SemanticDiagnostics.Error(
                        $"{owner.Kind} '{owner.Key}' names a sequence with an empty string ('{name}'), which PostgreSQL refuses (invalid name syntax).",
                        owner.Location ?? fallbackLocation,
                        nameof(SequenceLiteralCheck));
                    continue;
                }

                if (reported.Add(name) && Missing(model, path, name, sequencesOnly: true))
                {
                    yield return Report(model, owner, "sequence", name, fallbackLocation, lenientForExtensions: false);
                }
            }

            foreach (var (kind, name) in ObjectNameLiterals.Identifiers(text))
            {
                // A '...'::regclass literal may name a table, a view or an index as well as a sequence; the other identifier types are not checked here.
                if (kind == "regclass" && reported.Add(name) && Missing(model, path, name, sequencesOnly: false))
                {
                    yield return Report(model, owner, "relation", name, fallbackLocation, lenientForExtensions: true);
                }
            }
        }
    }

    private static SemanticDiagnostic Report(DatabaseModel model, ISemanticNode owner, string what, string name, SemanticLocation? fallbackLocation, bool lenientForExtensions)
    {
        var severity = SchemaScopeSeverity.ForReference(model, SchemaScopeSeverity.SchemaOfObjectReference(name));
        if (lenientForExtensions)
        {
            // A relation an extension provides is not individually known, as a function it provides is not (BuiltInFunctions.MissingFunctionSeverity).
            severity = SchemaScopeSeverity.Lenient(BuiltInFunctions.MissingFunctionSeverity(model), severity);
        }

        var message = $"{owner.Kind} '{owner.Key}' references missing {what} '{name}'.";
        // Stryker disable once NullCoalescing : a column read from SQL has its own place whenever its table has one (a copied column keeps its source's), so the fallback is never needed; this also ignores the remove-left and left-to-right mutants, which AReportIsPlacedAtItsObject and AColumnsReportIsPlacedAtTheColumn kill
        var location = owner.Location ?? fallbackLocation;
        return severity == SemanticDiagnosticSeverity.Warning
            ? SemanticDiagnostics.Warning(message, location, nameof(SequenceLiteralCheck))
            : SemanticDiagnostics.Error(message, location, nameof(SequenceLiteralCheck));
    }

    private static bool Missing(DatabaseModel model, IReadOnlyList<string> path, string name, bool sequencesOnly)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        var parts = name.Split('.', StringSplitOptions.TrimEntries);
        if (parts.Length > 1 && PostgreSqlSystemReferences.IsBuiltInSchema(parts[0]))
        {
            return false;
        }

        if (!sequencesOnly && parts.Length == 1 && PostgreSqlSystemReferences.IsBuiltInRelation(name))
        {
            return false;
        }

        var keys = parts.Length > 1
            ? [name]
            : path.Select(schema => DatabaseModel.CreateKey(schema, name)).ToArray();
        foreach (var key in keys)
        {
            if (model.TryGetSequence(key, out _)
                || (!sequencesOnly && (model.TryGetTable(key, out _) || model.TryGetView(key, out _) || model.TryGetIndex(key, out _))))
            {
                return false;
            }
        }

        return true;
    }
}

namespace Hkmast.Semantics;

/// <summary>
/// Gives a collation made <c>FROM</c> another one of the project's the settings it copies (G-397). PostgreSQL stores the source's provider, locale
/// (<c>collcollate</c> and <c>collctype</c>, or the ICU or builtin locale), determinism, and rules in the new collation, never the <c>FROM</c>, so a database holds the
/// settings and the project's collation is compared by them; the copy is deployed as written (<c>FROM</c>), which makes the server copy them again. A source that
/// is not the project's (<c>"C"</c>, <c>"POSIX"</c>, an ICU or operating-system collation) is left unresolved here: offline its settings are not known, and the
/// server renders them when <c>diff</c> and <c>publish</c> compare (<c>ServerCollationSourceResolver</c>). A source may itself be a copy; a cycle is left unresolved.
/// <c>FROM "default"</c> is an error, as PostgreSQL refuses it.
/// </summary>
internal sealed class CollationSourcePass
{
    public DatabaseModel Execute(DatabaseModel model)
    {
        // Stryker disable once Statement : internal pass; the pipeline always passes a model
        ArgumentNullException.ThrowIfNull(model);

        if (!model.Collations.Values.Any(static collation => collation.FromName is not null))
        {
            return model;
        }

        var diagnostics = model.Diagnostics as IList<SemanticDiagnostic>;
        var collations = new Dictionary<string, CollationDefinition>(model.Collations, Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var collation in model.Collations.Values.Where(static collation => collation.FromName is not null))
        {
            if (string.Equals(CollationNames.Plain(collation.FromName!), "default", StringComparison.Ordinal) && CollationNames.FindDeclared(collation.FromName!, model, collation.SchemaName) is null)
            {
                diagnostics?.Add(SemanticDiagnostics.Error($"CREATE COLLATION {collation.SchemaName}.{collation.Name} FROM \"default\": PostgreSQL cannot copy the collation \"default\".", collation.Location, nameof(CollationSourcePass)));
                // Stryker disable once Statement : a FROM "default" that is not the project's has no source to resolve, so going on to Resolve changes nothing
                continue;
            }

            if (Resolve(model, collation, [collation.Key]) is { } source)
            {
                collations[collation.Key] = collation with
                {
                    Provider = source.Provider,
                    Locale = source.Locale,
                    LcCollate = source.LcCollate,
                    LcCtype = source.LcCtype,
                    IsDeterministic = source.IsDeterministic,
                    Rules = source.Rules,
                    IsFromResolved = true,
                };
            }
        }

        model.Collations = collations;
        return model;
    }

    // The collation a copy is made from, with its own settings: a copy of a copy is followed to the collation that has them. Null when the source is not the project's.
    private static CollationDefinition? Resolve(DatabaseModel model, CollationDefinition collation, HashSet<string> seen)
    {
        if (collation.FromName is null)
        {
            return collation;
        }

        var source = CollationNames.FindDeclared(collation.FromName, model, collation.SchemaName);
        if (source is null || !seen.Add(source.Key))
        {
            return null;
        }

        return Resolve(model, source, seen);
    }
}

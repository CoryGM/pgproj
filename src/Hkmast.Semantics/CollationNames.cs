namespace Hkmast.Semantics;

/// <summary>
/// How two spellings of a collation's name are told to be the same (G-155, G-156). A project writes <c>COLLATE "C"</c>, <c>COLLATE pg_catalog."C"</c>, or <c>COLLATE ci</c> for
/// <c>app.ci</c>; the database reports <c>pg_catalog."C"</c> and <c>app.ci</c>.
/// </summary>
public static class CollationNames
{
    /// <summary>
    /// The project's collation that a name resolves to (G-397): a qualified name exactly, an unqualified one along the search path its object resolves names on, then
    /// in the object's own schema (the order <c>DependencyAnalyzer</c> finds it in). Null when the model declares none, as for a built-in collation.
    /// </summary>
    public static CollationDefinition? FindDeclared(string name, DatabaseModel model, string? objectSchema)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(model);

        var parts = Parts(name);
        if (parts.Count > 1)
        {
            return model.TryGetCollation(DatabaseModel.CreateKey(parts[^2], parts[^1]), out var qualified) ? qualified : null;
        }

        foreach (var schema in model.SearchPathFor(objectSchema).Append(objectSchema ?? "public"))
        {
            // Stryker disable once Logical : TryGetCollation returns true only with the collation it found, so the null test decides nothing
            if (model.TryGetCollation(DatabaseModel.CreateKey(schema, parts[0]), out var found) && found is not null)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>A collation name without quotes or <c>pg_catalog.</c>, in lower case.</summary>
    public static string Plain(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        var unquoted = name.Replace("\"", string.Empty, StringComparison.Ordinal).Trim();
        return (unquoted.StartsWith("pg_catalog.", StringComparison.OrdinalIgnoreCase) ? unquoted["pg_catalog.".Length..] : unquoted).ToLowerInvariant();
    }

    /// <summary>
    /// Whether two collation names, either of which may be missing, name the same collation, without a model to resolve them in: compared exactly (G-355), after quotes
    /// and a <c>pg_catalog</c> schema are taken off; an unqualified name is the same as a qualified one with the same name. No collation and <c>default</c> are the same.
    /// The comparison that decides what <c>diff</c> reports resolves names in their models instead (<see cref="Same(string?, DatabaseModel?, string?, string?, DatabaseModel?, string?)"/>).
    /// </summary>
    public static bool Same(string? first, string? second) => Same(first, null, null, second, null, null);

    /// <summary>
    /// Whether two collation names name the same collation as PostgreSQL resolves them (G-355): exactly, since a quoted name keeps its case (<c>app."CI"</c> is not
    /// <c>app.ci</c>), and an unqualified name along the search path its object resolves names on, among the collations its model declares (<c>ci</c> is <c>app.ci</c> when
    /// <c>app</c> is on the path and declares it). A name the model does not find is a built-in or one the model does not hold: it is the same as the same name in
    /// <c>pg_catalog</c> or in a schema on that path, so the database's <c>pg_catalog."C"</c> is the project's <c>"C"</c>, and a collation in <c>public</c> that the live
    /// read prints unqualified is the project's <c>public.ci</c>. No collation and <c>default</c> are the same.
    /// </summary>
    public static bool Same(string? first, DatabaseModel? firstModel, string? firstSchema, string? second, DatabaseModel? secondModel, string? secondSchema)
        => Same(first, firstModel, firstSchema, null, second, secondModel, secondSchema, null);

    /// <summary>
    /// As above, for objects that may have been written inside <c>CREATE SCHEMA s ...</c> (G-416): <paramref name="firstElementOf"/> and <paramref name="secondElementOf"/> are
    /// that schema (<see cref="SchemaElementSearchPath.SchemaOf"/>), or null for an object written on its own. PostgreSQL creates an element with <c>s</c> first on the
    /// search path, so an unqualified name it writes is <c>s</c>'s collation when <c>s</c> has one, ahead of the path its schema would otherwise use (G-415).
    /// </summary>
    public static bool Same(
        string? first, DatabaseModel? firstModel, string? firstSchema, string? firstElementOf, string? second, DatabaseModel? secondModel, string? secondSchema, string? secondElementOf)
    {
        var a = Resolve(first, firstModel, firstSchema, firstElementOf);
        var b = Resolve(second, secondModel, secondSchema, secondElementOf);
        if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal))
        {
            return false;
        }

        if (a.Schema is not null && b.Schema is not null)
        {
            return string.Equals(a.Schema, b.Schema, StringComparison.Ordinal);
        }

        return (a.Schema is null && Reaches(firstModel, firstSchema, firstElementOf, b.Schema)) || (b.Schema is null && Reaches(secondModel, secondSchema, secondElementOf, a.Schema));
    }

    // The path an object's unqualified names are resolved along: an element of CREATE SCHEMA s has s first (G-415, G-416), then the path of its schema.
    private static IReadOnlyList<string> PathOf(DatabaseModel model, string? objectSchema, string? elementOf)
        => elementOf is null ? model.SearchPathFor(objectSchema) : SchemaElementSearchPath.Prepend(elementOf, model.OwnSearchPathFor(elementOf));

    // An unresolved name reaches a qualified one in pg_catalog, or in a schema on its object's path; without a model, any schema.
    private static bool Reaches(DatabaseModel? model, string? objectSchema, string? elementOf, string? schema)
        => schema is null
            || string.Equals(schema, "pg_catalog", StringComparison.Ordinal)
            || model is null
            || PathOf(model, objectSchema, elementOf).Contains(schema, StringComparer.Ordinal);

    /// <summary>
    /// The collation a name resolves to: its schema (null when it is unqualified and the model finds it in no schema on the path) and its name, both exact. No collation
    /// and <c>default</c> resolve to <c>pg_catalog.default</c>.
    /// </summary>
    private static (string? Schema, string Name) Resolve(string? name, DatabaseModel? model, string? objectSchema, string? elementOf = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return ("pg_catalog", "default");
        }

        var parts = Parts(name);
        var last = parts[^1];
        if (parts.Count > 1)
        {
            return (parts[^2], last);
        }

        if (string.Equals(last, "default", StringComparison.Ordinal))
        {
            return ("pg_catalog", "default");
        }

        if (model is not null)
        {
            foreach (var schema in PathOf(model, objectSchema, elementOf))
            {
                // Stryker disable once Logical : TryGetCollation returns true only with the collation it found, so the null test decides nothing
                if (model.TryGetCollation(DatabaseModel.CreateKey(schema, last), out var found) && found is not null)
                {
                    return (schema, last);
                }
            }
        }

        return (null, last);
    }

    /// <summary>The parts of a dotted name, each exact: a quoted part loses its quotes (and a doubled quote is one), an unquoted part is kept as it is.</summary>
    private static List<string> Parts(string name)
    {
        var parts = new List<string>();
        var current = new System.Text.StringBuilder();
        var quoted = false;
        var text = name.Trim();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '"')
            {
                if (quoted && i + 1 < text.Length && text[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (c == '.' && !quoted)
            {
                parts.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        parts.Add(current.ToString());
        return parts;
    }

    /// <summary>
    /// A collation name resolved in its model (G-355), as one comparable string: the collation the search path finds for an unqualified name, named
    /// <c>schema.name</c>, exact, and without its schema when that is <c>pg_catalog</c> or <c>public</c>; an unqualified name the model does not declare stays as
    /// it is. For a comparison that must be made one side at a time (a composite field's, which deploy compares again without the models); it takes an
    /// undeclared <c>ci</c> for the database's <c>public.ci</c> whatever the path.
    /// </summary>
    public static string? Resolved(string? name, DatabaseModel? model, string? objectSchema)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        var (schema, last) = Resolve(name, model, objectSchema);
        return schema is null or "pg_catalog" or "public" ? last : schema + "." + last;
    }

    /// <summary>A composite field's collation as compared: <see cref="CompositeTypeFieldDefinition.ComparedCollationName"/> once normalized, else its name as written.</summary>
    public static string FieldComparable(CompositeTypeFieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (field.ComparedCollationName is { } resolved)
        {
            return resolved == "default" ? string.Empty : resolved;
        }

        return FieldComparable(field.CollationName);
    }

    /// <summary>A composite field's collation as compared (G-192, G-355): empty for none or <c>default</c>, else <see cref="Comparable"/>.</summary>
    public static string FieldComparable(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var comparable = Comparable(name);
        return comparable == "default" ? string.Empty : comparable;
    }

    /// <summary>A collation name as one comparable string, exact (G-355): quotes off, and no schema when it is <c>pg_catalog</c> or <c>public</c>.</summary>
    public static string Comparable(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var parts = Parts(name);
        return parts.Count > 1 && parts[^2] is "pg_catalog" or "public" ? parts[^1] : string.Join('.', parts);
    }
}

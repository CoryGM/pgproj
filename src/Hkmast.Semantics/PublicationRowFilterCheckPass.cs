using System.Text.Json;

namespace Hkmast.Semantics;

/// <summary>
/// What PostgreSQL refuses in a publication's row filter (G-398), reported by <c>build</c> rather than when <c>publish</c> runs, where the server answers every one
/// of them with <c>0A000 invalid publication WHERE expression</c> (checked on PostgreSQL 15 to 18, which agree): a column or cast of a user-defined type (an enum,
/// a domain, a composite, an extension's type), a user-defined function, operator, or collation, a system column (<c>ctid</c>, <c>xmin</c>), a function that is not
/// immutable (<c>now()</c>, <c>random()</c>, <c>current_date</c>), a subquery, and an aggregate or window function. A new pass, after the others; it changes nothing
/// they do (<c>copilot-semantic.md</c> §2).
/// </summary>
/// <remarks>
/// A function the project does not declare and PostgreSQL does not provide is an extension's (or a typo): the server refuses it too, but the model cannot tell
/// which, so it is reported like a missing function elsewhere: an error, or a warning when the project declares an extension (<see cref="BuiltInFunctions.MissingFunctionSeverity"/>)
/// or the name is outside the listed <c>schemas</c> (<see cref="SchemaScopeSeverity"/>). The same holds for a cast to a type neither built in nor declared. Only the
/// built-in functions listed in <see cref="NonImmutableFunctions"/> are known to be not immutable; any other built-in is left to the server, so a stable function
/// outside the list (<c>to_char(timestamptz, text)</c>) still reaches <c>publish</c>.
/// </remarks>
internal sealed class PublicationRowFilterCheckPass
{
    /// <summary>
    /// Built-in functions of which no overload is immutable (volatile or stable), so a row filter that calls one is refused. Each name is checked against
    /// <c>pg_proc</c> by <c>PublicationRowFilterServerRulesTests</c>.
    /// </summary>
    internal static readonly IReadOnlyList<string> NonImmutableFunctions =
    [
        "clock_timestamp", "currval", "gen_random_uuid", "lastval", "nextval", "now", "pg_backend_pid", "pg_sleep", "random", "set_config",
        "setseed", "setval", "statement_timestamp", "timeofday", "transaction_timestamp", "txid_current", "current_setting", "current_schema",
        "current_database", "current_user", "session_user", "version", "pg_postmaster_start_time", "pg_my_temp_schema",
    ];

    // Built-in aggregates, which PostgreSQL refuses in a WHERE clause (42803) wherever it is written.
    internal static readonly IReadOnlyList<string> AggregateFunctions =
    [
        "array_agg", "avg", "bit_and", "bit_or", "bit_xor", "bool_and", "bool_or", "corr", "count", "covar_pop", "covar_samp", "every", "json_agg", "json_object_agg",
        "jsonb_agg", "jsonb_object_agg", "max", "min", "mode", "percentile_cont", "percentile_disc", "stddev", "stddev_pop", "stddev_samp", "string_agg", "sum",
        "var_pop", "var_samp", "variance", "xmlagg",
    ];

    private static readonly HashSet<string> Aggregates = new(AggregateFunctions, StringComparer.Ordinal);


    private static readonly HashSet<string> NonImmutableSet = new(NonImmutableFunctions, StringComparer.Ordinal);

    private static readonly SymbolTable BuiltIns = new(DatabaseModel.Empty);

    /// <summary>The words of a problem that is a name the search path does not find, which PostgreSQL refuses for that reason, not as a user-defined object.</summary>
    private const string NotOnPath = "which the search path (";

    private const string OffPathRule = "PostgreSQL looks an unqualified name up on the search path, not in the table's schema, so publish would fail with 'does not exist'.";

    private const string Rule = "PostgreSQL accepts only columns of built-in types, constants, built-in operators, built-in collations, and immutable built-in functions in a row filter, so publish would fail with 'invalid publication WHERE expression'.";

    public void Execute(DatabaseModel model)
    {
        // Stryker disable once statement : the class is internal and its one caller, SemanticPipeline, passes the model it builds, never null
        ArgumentNullException.ThrowIfNull(model);

        if (model.Diagnostics is not IList<SemanticDiagnostic> diagnostics)
        {
            return;
        }

        foreach (var publication in model.Publications.Values)
        {
            foreach (var table in publication.Tables.Where(static table => !string.IsNullOrWhiteSpace(table.FilterAst)))
            {
                Check(model, publication, table, diagnostics);
            }
        }
    }

    private static void Check(DatabaseModel model, PublicationDefinition publication, PublicationTableDefinition table, IList<SemanticDiagnostic> diagnostics)
    {
        JsonDocument document;
        try
        {
            document = Hkmast.Parser.PgQueryJson.Parse(table.FilterAst!);
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            var definition = FindTable(model, table);
            var found = new List<(string Problem, SemanticDiagnosticSeverity Severity)>();
            Walk(model, definition, document.RootElement, found);

            foreach (var (problem, severity) in found.Distinct())
            {
                var message = $"The publication {publication.Name}, table {table.Key}: its row filter {problem}. {(problem.Contains(NotOnPath, StringComparison.Ordinal) ? OffPathRule : Rule)}";
                diagnostics.Add(severity == SemanticDiagnosticSeverity.Error
                    ? SemanticDiagnostics.Error(message, publication.Location, nameof(PublicationRowFilterCheckPass))
                    : SemanticDiagnostics.Warning(message, publication.Location, nameof(PublicationRowFilterCheckPass)));
            }
        }
    }

    private static TableDefinition? FindTable(DatabaseModel model, PublicationTableDefinition table)
    {
        // Stryker disable once logical : TryGetTable gives a table exactly when it returns true, so either test alone decides the same
        if (model.TryGetTable(table.Key, out var exact) && exact is not null)
        {
            return exact;
        }

        // Stryker disable once block : the parser gives every publication table a schema (the default one when none is written) and the search path qualifier resolves it, so SchemaName is never null and this search is never made
        if (
            // Stryker disable once equality : the parser gives every publication table a schema (the default one when none is written) and the search path qualifier resolves it, so SchemaName is never null and this search is never made
            table.SchemaName is not null)
        {
            return null;
        }

        // Stryker disable once equality,block,linq : the parser gives every publication table a schema (the default one when none is written) and the search path qualifier resolves it, so SchemaName is never null and this search is never made
        return model.SearchPathFor(null)
            .Select(schema => model.TryGetTable(DatabaseModel.CreateKey(schema, table.TableName), out var onPath) ? onPath : null)
            .FirstOrDefault(static candidate => candidate is not null);
    }

    private static void Walk(DatabaseModel model, TableDefinition? table, JsonElement element, List<(string, SemanticDiagnosticSeverity)> found)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(model, table, item, found);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    switch (property.Name)
                    {
                        case "ColumnRef":
                            CheckColumn(model, table, property.Value, found);
                            break;
                        case "TypeCast":
                            CheckCast(model, table, property.Value, found);
                            break;
                        case "FuncCall":
                            CheckCall(model, table, property.Value, found);
                            break;
                        case "A_Expr":
                            CheckOperator(model, table, property.Value, found);
                            break;
                        case "CollateClause":
                            CheckCollation(model, table, property.Value, found);
                            break;
                        case "SubLink":
                            found.Add(("contains a subquery", SemanticDiagnosticSeverity.Error));
                            continue;
                        case "SQLValueFunction":
                            found.Add(($"uses {ValueFunction(property.Value)}, which is not immutable", SemanticDiagnosticSeverity.Error));
                            break;
                    }

                    Walk(model, table, property.Value, found);
                }

                break;
        }
    }

    private static void CheckColumn(DatabaseModel model, TableDefinition? table, JsonElement reference, List<(string, SemanticDiagnosticSeverity)> found)
    {
        if (Names(reference, "fields") is not { Count: > 0 } parts)
        {
            return;
        }

        var name = parts[^1];
        var column = table?.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
        if (column is null)
        {
            if (PostgreSqlSystemReferences.IsSystemColumn(name))
            {
                found.Add(($"uses the system column {name}", SemanticDiagnosticSeverity.Error));
            }

            return;
        }

        if (column.DataType is { Length: > 0 } dataType)
        {
            // Stryker disable once string : a column's DataType is its element type (the parser keeps an array's dimensions apart), so it never holds []
            var kind = ClassifyType(model, table!.SchemaName, dataType.Replace("[]", string.Empty, StringComparison.Ordinal).Split('.'));
            if (kind is TypeKind.Project or TypeKind.OffPath)
            {
                found.Add(($"uses the column {name}, whose type {dataType} is user-defined", SemanticDiagnosticSeverity.Error));
            }
            else if (kind == TypeKind.Unknown)
            {
                found.Add(($"uses the column {name}, whose type {dataType} is neither built in nor declared by the project", Lenient(model, dataType)));
            }
        }

        if (!string.IsNullOrWhiteSpace(column.CollationName) && (FindCollation(model, table!.SchemaName, column.CollationName.Split('.')) is not null || OffPathCollation(model, table.SchemaName, column.CollationName.Split('.')) is not null))
        {
            found.Add(($"uses the column {name}, whose collation {column.CollationName} is user-defined", SemanticDiagnosticSeverity.Error));
        }
    }

    private static void CheckCast(DatabaseModel model, TableDefinition? table, JsonElement cast, List<(string, SemanticDiagnosticSeverity)> found)
    {
        if (!cast.TryGetProperty("typeName", out var typeName) || Names(typeName, "names") is not { Count: > 0 } parts)
        {
            return;
        }

        var written = string.Join('.', parts.Where(static part => !string.Equals(part, "pg_catalog", StringComparison.Ordinal)));
        switch (ClassifyType(model, table?.SchemaName, parts))
        {
            case TypeKind.Project:
                found.Add(($"casts to the user-defined type {written}", SemanticDiagnosticSeverity.Error));
                break;
            case TypeKind.OffPath:
                // Found only in the table's schema, which PostgreSQL does not look in (G-482): it refuses the name as a type that does not exist.
                found.Add(($"casts to the type {written}, {NotOnPath}{string.Join(", ", model.SearchPathFor(table?.SchemaName))}) does not find; {DatabaseModel.CreateKey(table?.SchemaName, written)} is not on it", SemanticDiagnosticSeverity.Error));
                break;
            case TypeKind.Unknown:
                found.Add(($"casts to the type {written}, which is neither built in nor declared by the project", Lenient(model, written)));
                break;
        }
    }

    private static void CheckCall(DatabaseModel model, TableDefinition? table, JsonElement call, List<(string, SemanticDiagnosticSeverity)> found)
    {
        if (call.TryGetProperty("over", out _))
        {
            found.Add(("calls a window function", SemanticDiagnosticSeverity.Error));
            return;
        }

        if (Names(call, "funcname") is not { Count: > 0 } parts)
        {
            return;
        }

        var name = string.Join('.', parts);
        var simple = parts[^1];
        var isCatalog = parts.Count == 1 || (parts.Count == 2 && string.Equals(parts[0], "pg_catalog", StringComparison.Ordinal));
        var contextSchema = table?.SchemaName;

        if (FunctionReferences.Resolve(model, contextSchema, name) is not null || AggregateReferences.Find(model, contextSchema, name).Count > 0)
        {
            found.Add(($"calls the user-defined function {name}", SemanticDiagnosticSeverity.Error));
            return;
        }

        if (!isCatalog || !BuiltInFunctions.IsBuiltIn(name))
        {
            found.Add((
                $"calls the function {name}, which is neither built in nor declared by the project",
                SchemaScopeSeverity.Lenient(BuiltInFunctions.MissingFunctionSeverity(model), SchemaScopeSeverity.ForReference(model, SchemaScopeSeverity.SchemaOfObjectReference(name)))));
            return;
        }

        if (NonImmutableSet.Contains(simple))
        {
            found.Add(($"calls {simple}(), which is not immutable", SemanticDiagnosticSeverity.Error));
        }
        else if (Aggregates.Contains(simple) || IsTrue(call, "agg_star") || IsTrue(call, "agg_distinct") || call.TryGetProperty("agg_filter", out _) || call.TryGetProperty("agg_order", out _))
        {
            found.Add(($"calls the aggregate function {simple}", SemanticDiagnosticSeverity.Error));
        }
    }

    private static void CheckOperator(DatabaseModel model, TableDefinition? table, JsonElement expression, List<(string, SemanticDiagnosticSeverity)> found)
    {
        if (Names(expression, "name") is not { Count: > 0 } parts)
        {
            return;
        }

        var written = string.Join('.', parts);
        if (OperatorReferences.Resolve(model, [written], table?.SchemaName).Count > 0)
        {
            found.Add(($"uses the user-defined operator {written}", SemanticDiagnosticSeverity.Error));
        }
    }

    private static void CheckCollation(DatabaseModel model, TableDefinition? table, JsonElement clause, List<(string, SemanticDiagnosticSeverity)> found)
    {
        if (Names(clause, "collname") is not { Count: > 0 } parts)
        {
            return;
        }

        if (FindCollation(model, table?.SchemaName, parts) is not null)
        {
            found.Add(($"uses the user-defined collation {string.Join('.', parts)}", SemanticDiagnosticSeverity.Error));
        }
        else if (OffPathCollation(model, table?.SchemaName, parts) is { } offPath)
        {
            // Found only in the table's schema, which PostgreSQL does not look in (G-482).
            found.Add(($"uses the collation {string.Join('.', parts)}, {NotOnPath}{string.Join(", ", model.SearchPathFor(table?.SchemaName))}) does not find; {DatabaseModel.CreateKey(offPath.SchemaName, offPath.Name)} is not on it", SemanticDiagnosticSeverity.Error));
        }
    }

    private enum TypeKind
    {
        BuiltIn,
        Project,
        Unknown,

        /// <summary>No schema of the search path has it, but the table's schema does (G-482).</summary>
        OffPath,
    }

    private static TypeKind ClassifyType(DatabaseModel model, string? contextSchema, IReadOnlyList<string> parts)
    {
        var simple = parts[^1];
        if (parts.Count == 1 || (parts.Count == 2 && string.Equals(parts[0], "pg_catalog", StringComparison.Ordinal)))
        {
            if (parts.Count == 1)
            {
                // The search path only, as PostgreSQL looks (G-482); the table's schema is not on it unless the path names it.
                foreach (var schema in
                    // Stryker disable once linq : any schema that has the type makes it a project type, so the order the schemas are tried in does not matter
                    model.SearchPathFor(contextSchema))
                {
                    if (model.TryGetType(DatabaseModel.CreateKey(schema, simple), out _))
                    {
                        return TypeKind.Project;
                    }
                }

                if (contextSchema is not null && model.TryGetType(DatabaseModel.CreateKey(contextSchema, simple), out _))
                {
                    return TypeKind.OffPath;
                }
            }

            return BuiltIns.IsKnownBuiltInType(simple) ? TypeKind.BuiltIn : TypeKind.Unknown;
        }

        return model.TryGetType(string.Join('.', parts), out _) ? TypeKind.Project : TypeKind.Unknown;
    }

    private static CollationDefinition? FindCollation(DatabaseModel model, string? contextSchema, IReadOnlyList<string> parts)
    {
        if (parts.Count >= 2)
        {
            return model.TryGetCollation(string.Join('.', parts), out var qualified) ? qualified : null;
        }

        // The search path only, as PostgreSQL looks (G-482).
        foreach (var schema in
            // Stryker disable once linq : only whether a collation is found is used, so the order the schemas are tried in does not matter
            model.SearchPathFor(contextSchema))
        {
            if (model.TryGetCollation(DatabaseModel.CreateKey(schema, parts[0]), out var found))
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>An unqualified collation no schema of the search path has, found in the table's schema; null otherwise.</summary>
    private static CollationDefinition? OffPathCollation(DatabaseModel model, string? contextSchema, IReadOnlyList<string> parts)
        => parts.Count == 1 && contextSchema is not null && FindCollation(model, contextSchema, parts) is null
            && model.TryGetCollation(DatabaseModel.CreateKey(contextSchema, parts[0]), out var found)
                ? found
                : null;

    private static SemanticDiagnosticSeverity Lenient(DatabaseModel model, string reference)
        => SchemaScopeSeverity.Lenient(BuiltInFunctions.MissingFunctionSeverity(model), SchemaScopeSeverity.ForReference(model, SchemaScopeSeverity.SchemaOfObjectReference(reference)));

    private static string ValueFunction(JsonElement function)
    {
        var op = function.TryGetProperty("op", out var value) ? value.GetString() : null;
        // Stryker disable once conditional,logical,equality,string : libpg_query always gives an SQLValueFunction its op, an SVFOP_ name longer than the prefix, so the fallback is never taken and each test is always true
        return op is { Length: > 6 } && op.StartsWith("SVFOP_", StringComparison.Ordinal) ? op[6..].ToLowerInvariant() : "a value function";
    }

    private static bool IsTrue(JsonElement node, string property)
        // Stryker disable once logical : libpg_query leaves a false boolean out of its JSON, so a property that is there is true
        => node.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;

    private static List<string>? Names(JsonElement node, string field)
    {
        // Stryker disable once logical : libpg_query writes these fields only as lists, and a missing one leaves list Undefined, so either test alone decides the same
        if (!node.TryGetProperty(field, out var list) || list.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var names = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            if (item.TryGetProperty("String", out var text) && text.TryGetProperty("sval", out var value) && value.GetString() is { } part)
            {
                names.Add(part);
            }
            else
            {
                return null;
            }
        }

        return names;
    }
}

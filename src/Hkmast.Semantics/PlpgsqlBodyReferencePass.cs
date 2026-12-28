using System.Text.Json;
using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Reports what a PL/pgSQL routine's body names that the project does not define (G-303a), as a warning. The SQL the body runs (read by <c>PlpgsqlBodyReader</c>) goes
/// through <see cref="QueryAstReader"/> like a <c>LANGUAGE sql</c> body, but nothing it finds becomes a dependency: PostgreSQL does not check a PL/pgSQL body when the routine is created,
/// two routines may call each other, and a body may name a temporary table it creates, run dynamic SQL, or depend on a <c>search_path</c> set while it runs. So an order
/// is never changed and the report is never an error.
/// <para>
/// The reader is conservative, so that a warning can be believed: a relation the body creates itself (<c>CREATE TEMP TABLE</c>, <c>CREATE TABLE ... AS</c>) is not reported; neither
/// is a relation in a schema of PostgreSQL's own, a sequence, a function that is built in, or a project routine, procedure, or aggregate; a relation or function
/// the project defines is resolved as PostgreSQL resolves it, a qualified name in its schema and an unqualified one along the search path. Dynamic SQL
/// (<c>EXECUTE</c>) is not read, because its text is built at run time.
/// </para>
/// </summary>
internal sealed class PlpgsqlBodyReferencePass
{
    public DatabaseModel Execute(DatabaseModel model, IEnumerable<SqlSyntaxTree> syntaxTrees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(syntaxTrees);

        var diagnostics = new List<SemanticDiagnostic>();
        // A statement trigger's transition tables (REFERENCING NEW TABLE AS new_table) are relations in the function it runs.
        var transitionTables = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var trigger in model.Triggers.Values)
        {
            foreach (var name in new[] { trigger.OldTransitionTable, trigger.NewTransitionTable })
            {
                if (!string.IsNullOrWhiteSpace(name))
                {
                    transitionTables.Add(name);
                }
            }
        }

        var functions = new Dictionary<string, FunctionDefinition>(model.Functions, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var procedures = new Dictionary<string, ProcedureDefinition>(model.Procedures, Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var node in syntaxTrees.SelectMany(static tree => tree.Nodes))
        {
            switch (node)
            {
                case FunctionNode { PlpgsqlStatementAsts.Count: > 0 } function:
                {
                    // Stryker disable once string : the parser drops a function without a name, so the fallback is never written
                    var key = DatabaseModel.CreateRoutineKey(function.SchemaName, function.Name ?? "unknown_function", function.Signature?.RenderArgumentTypeSignature());
                    var references = Report(model, diagnostics, transitionTables, "function", key, function.SchemaName, RunPath(model, function.SchemaName, function.Signature), function.PlpgsqlStatementAsts, functions.GetValueOrDefault(key)?.Location);
                    if (functions.TryGetValue(key, out var definition))
                    {
                        functions[key] = definition with { PlpgsqlReferences = references };
                    }

                    break;
                }

                case ProcedureNode { PlpgsqlStatementAsts.Count: > 0 } procedure:
                {
                    // Stryker disable once string : the parser drops a procedure without a name, so the fallback is never written
                    var key = DatabaseModel.CreateRoutineKey(procedure.SchemaName, procedure.Name ?? "unknown_procedure", procedure.Signature?.RenderArgumentTypeSignature());
                    var references = Report(model, diagnostics, transitionTables, "procedure", key, procedure.SchemaName, RunPath(model, procedure.SchemaName, procedure.Signature), procedure.PlpgsqlStatementAsts, procedures.GetValueOrDefault(key)?.Location);
                    if (procedures.TryGetValue(key, out var definition))
                    {
                        procedures[key] = definition with { PlpgsqlReferences = references };
                    }

                    break;
                }
            }
        }

        return model with { Functions = functions, Procedures = procedures, Diagnostics = diagnostics.Count == 0 ? model.Diagnostics : [.. model.Diagnostics, .. diagnostics] };
    }

    /// <summary>
    /// The search path a PL/pgSQL body's unqualified names are looked up on when it runs: the routine's own <c>SET search_path</c>, else the project's, which
    /// stands for the session's (<c>FROM CURRENT</c> keeps the path it was created with, the project's). Never the routine's own schema as such (G-482).
    /// </summary>
    private static IReadOnlyList<string> RunPath(DatabaseModel model, string? schema, RoutineSignature? signature)
    {
        var setting = signature?.Settings.LastOrDefault(static setting => string.Equals(setting.Name, "search_path", StringComparison.OrdinalIgnoreCase));
        return setting is null || setting.IsFromCurrent
            ? model.SearchPathFor(schema)
            : setting.Values
                .Select(static value => value.Trim())
                .Select(static value => value.Length > 1 && value[0] == '"' && value[^1] == '"' ? value[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : value)
                .Where(static value => value.Length > 0 && value != "$user" && value != "pg_temp")
                .ToArray();
    }

    /// <summary>The first schema of <paramref name="path"/> with a table, view, or sequence of the name, and whether it is a sequence; null when none has one.</summary>
    private static (string Schema, bool IsSequence)? FirstOnPath(DatabaseModel model, IReadOnlyList<string> path, string name)
    {
        foreach (var schema in path)
        {
            var key = DatabaseModel.CreateKey(schema, name);
            if (model.TryGetSequence(key, out _))
            {
                return (schema, true);
            }

            if (model.TryGetTable(key, out _) || model.TryGetView(key, out _))
            {
                return (schema, false);
            }
        }

        return null;
    }

    private static PlpgsqlBodyReferences Report(DatabaseModel model, List<SemanticDiagnostic> diagnostics, HashSet<string> transitionTables, string kind, string key, string? schema, IReadOnlyList<string> path, IReadOnlyList<string> asts, SemanticLocation? location)
    {
        var created = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var ast in asts)
        {
            CollectCreatedRelations(ast, created);
        }

        var warned = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var relations = new List<BodyRelation>();
        var columns = new List<BodyColumn>();
        var functions = new List<BodyFunction>();
        foreach (var references in asts.Select(QueryAstReader.Collect))
        {
            foreach (var relation in references.Relations)
            {
                if ((relation.SchemaName is null && (created.Contains(relation.Name) || transitionTables.Contains(relation.Name)))
                    || QueryBodyBindingPass.IsBuiltIn(relation)
                    || (relation.SchemaName is not null && model.FindSequence(relation.SchemaName, relation.Name) is not null))
                {
                    continue;
                }

                if (relation.SchemaName is null)
                {
                    // PostgreSQL looks an unqualified name up on the search path when the body runs, so the first schema of the path that has a relation of
                    // the name is the one read (G-482: app.s was taken for s in app.f when the path was public, and the call failed).
                    var onPath = FirstOnPath(model, path, relation.Name);
                    if (onPath is { IsSequence: true })
                    {
                        continue;
                    }

                    if (onPath is null && OffPath(model, relation.Name) is { } offPath)
                    {
                        if (!offPath.IsSequence)
                        {
                            // Kept as before, so the table or view is still created first; a sequence is no relation a body reads rows of here.
                            relations.Add(new BodyRelation(relation.SchemaName, relation.Name));
                        }

                        if (warned.Add("relation:" + relation.Name))
                        {
                            diagnostics.Add(SemanticDiagnostics.Warning(
                                $"The PL/pgSQL body of {kind} '{key}' names '{relation.Name}', which its search path ({(path.Count == 0 ? "empty" : string.Join(", ", path))}) does not find: PostgreSQL looks the name up on the search path when the {kind} runs, not in the {kind}'s schema, so {offPath.Key} is not read. Qualify the name, or give the {kind} SET search_path.",
                                location,
                                nameof(PlpgsqlBodyReferencePass)));
                        }

                        continue;
                    }
                }

                relations.Add(new BodyRelation(relation.SchemaName, relation.Name));
                if ((relation.SchemaName is not null && !IsProjectSchema(model, relation.SchemaName))
                    || QueryBodyBindingPass.Resolve(model.Tables.Values, relation, schema, model.SearchPathFor(schema)) is not null
                    || QueryBodyBindingPass.Resolve(model.Views.Values, relation, schema, model.SearchPathFor(schema)) is not null)
                {
                    continue;
                }

                if (warned.Add("relation:" + QueryBodyBindingPass.Written(relation)))
                {
                    diagnostics.Add(SemanticDiagnostics.Warning(
                        $"The PL/pgSQL body of {kind} '{key}' names table or view '{QueryBodyBindingPass.Written(relation)}', which the project does not define.",
                        location,
                        nameof(PlpgsqlBodyReferencePass)));
                }
            }

            foreach (var column in references.Columns)
            {
                var relation = column.Relation;
                if ((relation.SchemaName is null && (created.Contains(relation.Name) || transitionTables.Contains(relation.Name))) || QueryBodyBindingPass.IsBuiltIn(relation))
                {
                    continue;
                }

                columns.Add(new BodyColumn(relation.SchemaName, relation.Name, column.Name));
            }

            foreach (var function in references.Functions)
            {
                if (BuiltInFunctions.IsBuiltIn(function))
                {
                    continue;
                }

                var dot = function.LastIndexOf('.');
                // Stryker disable once equality : a called name never starts with a dot (dot 0), so dot < 0 and dot <= 0 are the same
                functions.Add(dot < 0 ? new BodyFunction(null, function) : new BodyFunction(function[..dot], function[(dot + 1)..]));
                if (FunctionReferences.Resolve(model, schema, function) is not null
                    || IsProjectProcedure(model, function)
                    || AggregateReferences.Find(model, schema, function).Count > 0)
                {
                    continue;
                }

                if (warned.Add("function:" + function))
                {
                    diagnostics.Add(SemanticDiagnostics.Warning(
                        $"The PL/pgSQL body of {kind} '{key}' calls function '{function}', which the project does not define.",
                        location,
                        nameof(PlpgsqlBodyReferencePass)));
                }
            }
        }

        return new PlpgsqlBodyReferences([.. relations.Distinct()], [.. columns.Distinct()], [.. functions.Distinct()]);
    }

    /// <summary>A schema the project has something in: a name qualified with any other is another system's (an extension's, another project's), which the project could not define.</summary>
    /// <summary>A table, view, or sequence of the name the project declares in some schema (the first by key), and whether it is a sequence; null when it declares none.</summary>
    private static (string Key, bool IsSequence)? OffPath(DatabaseModel model, string name)
        => model.Sequences.Values.Select(static sequence => (Node: (ISemanticNode)sequence, IsSequence: true))
            .Concat(model.Tables.Values.Select(static table => (Node: (ISemanticNode)table, IsSequence: false)))
            .Concat(model.Views.Values.Select(static view => (Node: (ISemanticNode)view, IsSequence: false)))
            .Where(entry => string.Equals(entry.Node.Name, name, StringComparison.Ordinal))
            .OrderBy(static entry => entry.Node.Key, StringComparer.Ordinal)
            .Select(static entry => ((string Key, bool IsSequence)?)(entry.Node.Key, entry.IsSequence))
            .FirstOrDefault();

    private static bool IsProjectSchema(DatabaseModel model, string schema)
        => model.Schemas.Contains(schema, Hkmast.Parser.SqlIdentifiers.NameComparer)
            // A schema declared only by CREATE SCHEMA (G-486): its definition's key is SchemaKeys.Create(name), never the bare name.
            || model.SchemaDefinitions.ContainsKey(SchemaKeys.Create(schema))
            || model.Tables.Values.Any(table => string.Equals(table.SchemaName, schema, StringComparison.Ordinal))
            || model.Views.Values.Any(view => string.Equals(view.SchemaName, schema, StringComparison.Ordinal))
            || model.Functions.Values.Any(function => string.Equals(function.SchemaName, schema, StringComparison.Ordinal))
            || model.Sequences.Values.Any(sequence => string.Equals(sequence.SchemaName, schema, StringComparison.Ordinal));

    private static bool IsProjectProcedure(DatabaseModel model, string reference)
    {
        var dot = reference.LastIndexOf('.');
        // Stryker disable once conditional,equality : reference[(dot + 1)..] is the whole reference when dot is -1, so the conditional only saves a copy; and a called name never starts with a dot (dot 0) (the true and dot > 0 mutants here are killed by PlpgsqlBodyReferencePassTests)
        var name = dot < 0 ? reference : reference[(dot + 1)..];
        // Stryker disable once equality : a called name never starts with a dot (dot 0), so dot < 0 and dot <= 0 are the same
        var schema = dot < 0 ? null : reference[..dot];
        return model.Procedures.Values.Any(procedure => string.Equals(procedure.Name, name, StringComparison.Ordinal)
            && (schema is null || string.Equals(procedure.SchemaName, schema, StringComparison.Ordinal)));
    }

    /// <summary>The names of relations a statement creates (<c>CREATE [TEMP] TABLE</c>, <c>CREATE TABLE ... AS</c>, a view): the body makes them, so they are not missing.</summary>
    private static void CollectCreatedRelations(string astJson, HashSet<string> created)
    {
        try
        {
            using var document = PgQueryJson.Parse(astJson);
            Walk(document.RootElement, created);
        }
        catch (JsonException)
        {
            // Not a tree: nothing is read from it.
        }
    }

    private static void Walk(JsonElement node, HashSet<string> created)
    {
        switch (node.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in node.EnumerateObject())
                {
                    if (property.Name is "CreateStmt" or "ViewStmt" or "CreateTableAsStmt")
                    {
                        AddRelation(property.Value, created);
                    }

                    Walk(property.Value, created);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in node.EnumerateArray())
                {
                    Walk(item, created);
                }

                break;
        }
    }

    /// <summary><c>CreateStmt.relation</c>, <c>ViewStmt.view</c>, and <c>CreateTableAsStmt.into.rel</c>.</summary>
    private static void AddRelation(JsonElement statement, HashSet<string> created)
    {
        if (statement.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (var path in new[]
                 {
                     "relation",
                     "view",
                     "into",
                 })
        {
            // Stryker disable once logical : each of these properties is an object (a RangeVar or an IntoClause) when present, so either test alone skips exactly the missing ones
            if (!statement.TryGetProperty(path, out var target) || target.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var range = target.TryGetProperty("rel", out var inner) ? inner : target;
            if (range.ValueKind == JsonValueKind.Object && range.TryGetProperty("relname", out var name) && name.GetString() is { } relname)
            {
                created.Add(relname);
            }
        }
    }
}

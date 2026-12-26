using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Reports a <c>COMMENT ON</c> whose target the project does not have (G-475 for a table, a column and an index; G-489 for the other kinds), or that names it by
/// another kind (<c>COMMENT ON TABLE</c> of a view). The passes that apply comments passed such a comment over, so <c>build</c> said nothing and <c>publish</c>
/// failed on the server, which refuses it ("column "zz" of relation "public.t" does not exist", ""v" is not a table"). Like any missing reference, it is an error in
/// the project's schemas and a warning outside them (<see cref="SchemaScopeSeverity"/>), and a warning for what an extension may have made when the project declares
/// one (<see cref="BuiltInFunctions.MissingFunctionSeverity"/>). A routine's comment is <see cref="RoutineCommentDeclarations"/>'.
/// <para>
/// Runs after <see cref="DeepTypeStructurePass"/>, when every table's and composite type's columns, the indexes, and the key constraints (whose index a comment may name) are known. A comment
/// on a column of a table that takes columns from a parent, a partitioned table, or a <c>LIKE</c> source hkmast cannot read is left to
/// <see cref="InheritedColumnDefaultPass"/>, which reports it, or passed over, since the column may be there; so is one on a view's column when the view's column
/// names are not all certain (<see cref="ViewOutputColumns.CertainNames"/>).
/// </para>
/// </summary>
internal static class CommentTargetCheck
{
    private static readonly SymbolTable BuiltIns = new(DatabaseModel.Empty);

    public static DatabaseModel Apply(DatabaseModel model, IEnumerable<SqlSyntaxTree> trees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(trees);

        var diagnostics = new List<SemanticDiagnostic>(model.Diagnostics);
        var reported = false;
        foreach (var tree in trees)
        {
            foreach (var node in tree.ObjectComments)
            {
                if (Problem(model, node) is not { } problem)
                {
                    continue;
                }

                var location = SemanticLocation.Of(tree.FilePath, node.Range) ?? new SemanticLocation(tree.FilePath, null);
                var message = $"COMMENT ON {problem.Statement}: {problem.Reason}.";
                var severity = SchemaScopeSeverity.ForReference(model, node.SchemaName);
                if (problem.MayBeElsewhere)
                {
                    severity = SemanticDiagnosticSeverity.Warning;
                }

                diagnostics.Add(severity == SemanticDiagnosticSeverity.Warning
                    ? SemanticDiagnostics.Warning(message, location, nameof(CommentTargetCheck))
                    : SemanticDiagnostics.Error(message, location, nameof(CommentTargetCheck)));
                reported = true;
            }
        }

        return reported ? model with { Diagnostics = diagnostics } : model;
    }

    private sealed record Finding(string Statement, string Reason, bool MayBeElsewhere = false);

    private static Finding? Problem(DatabaseModel model, ObjectCommentNode node)
    {
        if (node.TableName is null)
        {
            return null;
        }

        var key = DatabaseModel.CreateKey(node.SchemaName, node.TableName);
        var shown = DatabaseModel.ShownKey(key);
        switch (node.ObjectKind)
        {
            case "Table":
                var isForeign = node.StatedKind == "FOREIGN TABLE";
                return model.Tables.TryGetValue(key, out var commented) && commented.IsForeign == isForeign
                    ? null
                    : new Finding($"{node.StatedKind ?? "TABLE"} {shown}", RelationOf(model, key) is { } other
                        ? $"{shown} is {other}, not a {(isForeign ? "foreign table" : "table")}"
                        : $"the project has no {(isForeign ? "foreign table" : "table")} of that name");

            case "Index":
                return model.Indexes.ContainsKey(key) || IsKeyOrExclusionIndex(model, node)
                    ? null
                    : new Finding($"INDEX {shown}", RelationOf(model, key) is { } relation ? $"{shown} is {relation}, not an index" : "the project has no index of that name");

            case "Column" when node.ColumnName is not null:
                var statement = $"COLUMN {shown}.{SqlIdentifiers.KeyPart(node.ColumnName)}";
                if (model.Tables.TryGetValue(key, out var table))
                {
                    return HasColumn(table, node.ColumnName) || ColumnsMayBeElsewhere(model, table)
                        ? null
                        : new Finding(statement, $"table {shown} has no column {SqlIdentifiers.KeyPart(node.ColumnName)}");
                }

                // A view's, a materialized view's, or a composite type's column may be commented on too.
                if (model.Views.TryGetValue(key, out var view))
                {
                    return ViewOutputColumns.CertainNames(view, model) is { } names && !names.Contains(node.ColumnName, StringComparer.Ordinal)
                        ? new Finding(statement, $"{(view.IsMaterialized ? "materialized view" : "view")} {shown} has no column {SqlIdentifiers.KeyPart(node.ColumnName)}")
                        : null;
                }

                if (model.Types.TryGetValue(key, out var type) && !IsExtension(type))
                {
                    return !type.IsComposite ? new Finding(statement, $"{shown} is a type without columns")
                        : type.CompositeFields.Any(field => string.Equals(field.Name, node.ColumnName, StringComparison.Ordinal)) ? null
                        : new Finding(statement, $"composite type {shown} has no column {SqlIdentifiers.KeyPart(node.ColumnName)}");
                }

                return new Finding(statement, $"the project has no table, view, or composite type {shown}");

            case "Constraint" or "Trigger" or "Policy" when node.ObjectName is not null:
                return OnTableProblem(model, node);

            case "View" or "Sequence" or "Type" or "Collation" or "Statistics" or "TextSearchDictionary" or "TextSearchConfiguration" or "Schema":
                return NamedProblem(model, node, shown);

            default:
                return null;
        }
    }

    /// <summary>A comment on a constraint, a trigger, or a policy, which its table (or, for a trigger, a view) must have.</summary>
    private static Finding? OnTableProblem(DatabaseModel model, ObjectCommentNode node)
    {
        var kind = node.ObjectKind.ToLowerInvariant();
        var name = SqlIdentifiers.KeyPart(node.ObjectName!);
        foreach (var schema in Schemas(model, node))
        {
            var isThere = node.ObjectKind switch
            {
                "Trigger" => model.Triggers.ContainsKey(DatabaseModel.CreateTriggerKey(schema, node.TableName, node.ObjectName!)),
                "Policy" => model.Policies.ContainsKey(DatabaseModel.CreatePolicyKey(schema, node.TableName, node.ObjectName!)),
                _ => model.Constraints.ContainsKey(DatabaseModel.CreateConstraintKey(schema, node.TableName, node.ObjectName)),
            };
            if (isThere)
            {
                return null;
            }
        }

        // The relation the statement names: the first the path has.
        var key = Schemas(model, node).Select(schema => DatabaseModel.CreateKey(schema, node.TableName!)).FirstOrDefault(candidate => RelationOf(model, candidate) is not null)
            ?? DatabaseModel.CreateKey(node.SchemaName, node.TableName!);
        var shown = DatabaseModel.ShownKey(key);
        var statement = $"{kind.ToUpperInvariant()} {name} ON {shown}";
        if (RelationOf(model, key) is null)
        {
            return new Finding(statement, $"the project has no table{(node.ObjectKind == "Trigger" ? " or view" : string.Empty)} {shown}");
        }

        if (!model.Tables.TryGetValue(key, out var table))
        {
            return new Finding(statement, $"{shown} has no {kind} {name}");
        }

        if (node.ObjectKind == "Constraint")
        {
            // Every NOT NULL column of a PostgreSQL 18 database has a constraint, which a comment may name; one the project named has its comment (G-235).
            if (table.Columns.Any(column => !column.AllowsNull && string.Equals(column.NotNullName, node.ObjectName, StringComparison.Ordinal)))
            {
                return null;
            }

            if (table.Columns.FirstOrDefault(column => string.Equals($"{table.Name}_{column.Name}_not_null", node.ObjectName, StringComparison.Ordinal)) is { } notNull)
            {
                return new Finding(statement, $"the project does not name the NOT NULL constraint of column {SqlIdentifiers.KeyPart(notNull.Name)}, so the comment is ignored; name it (CONSTRAINT {name} NOT NULL) to give it one", MayBeElsewhere: true);
            }
        }

        // What a partition or a child takes from its parent (a constraint, or, for a partition, a trigger) is there in PostgreSQL and not in the project's table.
        var takesFromParent = node.ObjectKind != "Policy"
            && (!string.IsNullOrWhiteSpace(table.PartitionOfTableName) || (node.ObjectKind == "Constraint" && ColumnsMayBeElsewhere(model, table)));
        return takesFromParent
            ? new Finding(statement, $"the project declares no {kind} {name} on table {shown} itself, so the comment is ignored", MayBeElsewhere: true)
            : new Finding(statement, $"table {shown} has no {kind} {name}");
    }

    /// <summary>A comment on an object found by its name alone, which an extension the project declares may have made.</summary>
    private static Finding? NamedProblem(DatabaseModel model, ObjectCommentNode node, string shown)
    {
        var name = node.TableName!;
        if (PostgreSqlSystemReferences.IsBuiltInSchema(node.SchemaName) || (node.ObjectKind == "Type" && node.IsSchemaDefaulted && BuiltIns.IsKnownBuiltInType(name)))
        {
            return null;
        }

        string? otherKind = null;
        foreach (var schema in Schemas(model, node))
        {
            var key = DatabaseModel.CreateKey(schema, name);
            var isThere = node.ObjectKind switch
            {
                "View" => model.Views.TryGetValue(key, out var view) && view.IsMaterialized == (node.StatedKind == "MATERIALIZED VIEW"),
                "Sequence" => model.Sequences.ContainsKey(key),
                // A table and a view have a row type of their name, which COMMENT ON TYPE takes too.
                "Type" when node.StatedKind == "DOMAIN" => model.Types.TryGetValue(key, out var domain) && string.Equals(domain.TypeKind, "domain", StringComparison.OrdinalIgnoreCase),
                "Type" => model.Types.ContainsKey(key) || model.Tables.ContainsKey(key) || model.Views.ContainsKey(key),
                "Collation" => model.Collations.ContainsKey(DatabaseModel.CreateCollationKey(schema, name)),
                "Statistics" => model.Statistics.ContainsKey(DatabaseModel.CreateStatisticsKey(schema, name)),
                "TextSearchDictionary" => model.TextSearchDictionaries.ContainsKey(DatabaseModel.CreateTextSearchDictionaryKey(schema, name)),
                "TextSearchConfiguration" => model.TextSearchConfigurations.ContainsKey(DatabaseModel.CreateTextSearchConfigurationKey(schema, name)),
                _ => SchemaIsThere(model, name),
            };
            if (isThere)
            {
                return null;
            }

            otherKind ??= node.ObjectKind is "View" or "Sequence" ? RelationOf(model, key)
                : node.StatedKind == "DOMAIN" && model.Types.TryGetValue(key, out var type) && !IsExtension(type) ? "another type"
                : null;
        }

        var kind = node.ObjectKind switch
        {
            "TextSearchDictionary" => "TEXT SEARCH DICTIONARY",
            "TextSearchConfiguration" => "TEXT SEARCH CONFIGURATION",
            _ => node.StatedKind ?? node.ObjectKind.ToUpperInvariant(),
        };
        var target = node.ObjectKind == "Schema" ? SqlIdentifiers.KeyPart(name) : shown;
        var words = kind == "STATISTICS" ? "statistics object" : kind.ToLowerInvariant();
        if (otherKind is not null)
        {
            return new Finding($"{kind} {target}", $"{target} is {otherKind}, not a {words}");
        }

        return BuiltInFunctions.MissingFunctionSeverity(model) == SemanticDiagnosticSeverity.Warning
            ? new Finding($"{kind} {target}", $"the project has no {words} of that name; an extension may have made it", MayBeElsewhere: true)
            : new Finding($"{kind} {target}", $"the project has no {words} of that name");
    }

    /// <summary>The schemas the target may be in: the one written, or, for a name without one, the search path's, as PostgreSQL looks.</summary>
    private static IEnumerable<string?> Schemas(DatabaseModel model, ObjectCommentNode node)
        => node.IsSchemaDefaulted ? model.SearchPath.Append(node.SchemaName).Distinct() : [node.SchemaName];

    /// <summary>What the relation of that key is, with its article; null when the project has none. Tables, views, sequences, indexes, and composite types share their names.</summary>
    private static string? RelationOf(DatabaseModel model, string key)
        => model.Tables.TryGetValue(key, out var table) ? table.IsForeign ? "a foreign table" : "a table"
            : model.Views.TryGetValue(key, out var view) ? view.IsMaterialized ? "a materialized view" : "a view"
            : model.Sequences.ContainsKey(key) ? "a sequence"
            : model.Indexes.ContainsKey(key) ? "an index"
            : model.Types.TryGetValue(key, out var type) && type.IsComposite ? "a composite type"
            : null;

    private static bool IsExtension(TypeDefinition type) => string.Equals(type.TypeKind, "extension", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the schema is there once the project is published: <c>public</c>, one the project declares, or one an object of the project is in, which <c>publish</c> creates.</summary>
    private static bool SchemaIsThere(DatabaseModel model, string name)
        => string.Equals(name, "public", StringComparison.Ordinal)
            || model.SchemaDefinitions.Values.Any(schema => schema.IsDeclared && string.Equals(schema.Name, name, StringComparison.Ordinal))
            || new IEnumerable<ISemanticNode>[]
            {
                model.Tables.Values, model.Views.Values, model.Types.Values, model.Sequences.Values, model.Functions.Values, model.Procedures.Values, model.Aggregates.Values,
                model.Operators.Values, model.Collations.Values, model.Statistics.Values, model.TextSearchDictionaries.Values, model.TextSearchConfigurations.Values,
            }.Any(nodes => nodes.Any(node => string.Equals(node.SchemaName, name, StringComparison.Ordinal)));

    private static bool HasColumn(TableDefinition table, string name)
        => table.Columns.Any(column => string.Equals(column.Name, name, StringComparison.Ordinal));

    /// <summary>
    /// Whether the table takes columns from somewhere this check does not look: a parent or a partitioned table (whose columns a later pass adds, and whose
    /// comments <see cref="InheritedColumnDefaultPass"/> checks), or a <c>LIKE</c> source the project does not declare as a table or a composite type.
    /// </summary>
    private static bool ColumnsMayBeElsewhere(DatabaseModel model, TableDefinition table)
        => table.InheritsFrom.Count > 0
            || !string.IsNullOrWhiteSpace(table.PartitionOfTableName)
            || table.LikeClauses.Any(like => DatabaseModel.CreateKey(like.SchemaName, like.Name) is var source
                && !model.Tables.ContainsKey(source)
                && !model.Types.ContainsKey(source));

    /// <summary>The index of a primary key, unique, or exclusion constraint, which has the constraint's name and is not an index of the model's own (G-295).</summary>
    private static bool IsKeyOrExclusionIndex(DatabaseModel model, ObjectCommentNode node)
        => model.Constraints.Values.Any(constraint =>
            string.Equals(constraint.Name, node.TableName, StringComparison.Ordinal)
            && string.Equals(constraint.SchemaName, node.SchemaName, StringComparison.Ordinal)
            && constraint.ConstraintType?.Trim().ToUpperInvariant() is { } type
            && (type.Contains("PRIMARY", StringComparison.Ordinal) || type.Contains("UNIQUE", StringComparison.Ordinal) || type.Contains("EXCLU", StringComparison.Ordinal)));
}

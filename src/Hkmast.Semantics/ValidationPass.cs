// Step 5 — ValidationPass
// Implement the ValidationPass for the semantic pipeline.
// This pass performs *shallow, structural validation* of semantic definitions.
// It runs AFTER DependencyPass and BEFORE SemanticBinder.
//
// === Goals ===
// 1. Validate basic structural correctness of semantic definitions:
//      - Tables have unique column names
//      - Columns have required metadata (name, raw type)
//      - Constraints reference existing columns (name-only check)
//      - Indexes reference existing columns (name-only check)
//      - Functions have required metadata (name, language)
//      - Views have required metadata (name)
// 2. Produce SqlDiagnostic entries for structural issues.
// 3. Do NOT:
//      - resolve references (SemanticBinder)
//      - validate types (TypeResolutionPass)
//      - validate expressions (ExpressionNormalizationPass)
//      - validate dependency correctness (DeepDependencyPass)
//      - validate CHECK expressions (ExpressionMappingPass)
// 4. ValidationPass must remain shallow and name‑based.
//
// === Requirements ===
// - Create a ValidationPass class with:
//       DatabaseModel Execute(DatabaseModel model)
// - For each semantic definition:
//       - Validate structural correctness
//       - Emit SqlDiagnostic entries for issues
//       - Return a new DatabaseModel with updated diagnostics
// - Add helper methods:
//       - ValidateTable(TableDefinition table)
//       - ValidateColumn(ColumnDefinition column)
//       - ValidateConstraint(ConstraintDefinition constraint, TableDefinition table)
//       - ValidateIndex(IndexDefinition index, TableDefinition table)
//       - ValidateFunction(FunctionDefinition function)
//       - ValidateView(ViewDefinition view)
// - Add helper for diagnostic creation:
//       - AddDiagnostic(List<SqlDiagnostic> diagnostics, string message, string source)
//
// === Structural Validation Rules ===
// - TableDefinition:
//       * Columns must have unique names
//       * Columns must have non-null RawType
// - ColumnDefinition:
//       * ColumnName must not be null/empty
//       * RawType must not be null/empty
// - ConstraintDefinition:
//       * ConstraintName must not be null/empty
//       * Column references must exist in the owning table (name-only check)
//       * FK referenced columns must be present in the raw dependency list (name-only check)
// - IndexDefinition:
//       * IndexName must not be null/empty
//       * Column references must exist in the owning table (name-only check)
// - FunctionDefinition:
//       * FunctionName must not be null/empty
//       * Language must not be null/empty
// - ViewDefinition:
//       * ViewName must not be null/empty
//
// === TODO for deeper validation (later passes) ===
// - CHECK expression validation (ExpressionMappingPass)
// - FK match types and actions (DeepDependencyPass)
// - Type correctness (TypeResolutionPass)
// - Semantic resolution (SemanticBinder)
// - Expression normalization (ExpressionNormalizationPass)
//
// === Copilot Guidance ===
// Generate scaffolding and initial implementations.
// Focus on shallow structural validation only.
// Emit SqlDiagnostic entries for structural issues.
// Leave TODO comments for deeper validation that belongs in later passes.
// Begin by generating ValidationPass.cs with an Execute() method and stubs for
// ValidateTable(), ValidateColumn(), ValidateConstraint(), ValidateIndex(),
// ValidateFunction(), ValidateView(), and AddDiagnostic().


namespace Hkmast.Semantics;

internal sealed class ValidationPass
{
    public DatabaseModel Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var diagnostics = new List<SemanticDiagnostic>(model.Diagnostics);

        foreach (var table in model.Tables.Values)
        {
            ValidateTable(table, diagnostics);
            WarnRenameOfAKeptColumn(table, diagnostics);

            foreach (var column in table.Columns)
            {
                ValidateColumn(column, diagnostics);
            }
        }

        foreach (var constraint in model.Constraints.Values)
        {
            if (!TryGetOwningTable(model, constraint.SchemaName, constraint.TableName, out var table))
            {
                AddDiagnostic(
                    diagnostics,
                    $"Constraint '{constraint.Key}' references missing owning table '{FormatReference(constraint.SchemaName, constraint.TableName)}'.",
                    nameof(ValidationPass),
                    SchemaScopeSeverity.ForReference(model, constraint.SchemaName), location: constraint.Location);
                // Stryker disable once statement : ValidateConstraint finds nothing to report for a constraint with no table: its name is always set and its key lists are still empty (DeepConstraintMappingPass fills them later)
                continue;
            }

            // Stryker disable once statement : a constraint's name is always set (ConstraintNameAssigner) and its key lists are still empty here (DeepConstraintMappingPass fills them later), so the check finds nothing
            ValidateConstraint(model, constraint, table, diagnostics);
        }

        foreach (var index in model.Indexes.Values)
        {
            if (!TryGetOwningTable(model, index.SchemaName, index.TableName, out var table))
            {
                if (model.FindMaterializedView(index.SchemaName, index.TableName) is not null)
                {
                    // An index on a materialized view (G-171).
                    continue;
                }

                AddDiagnostic(
                    diagnostics,
                    $"Index '{index.Key}' references missing owning table '{FormatReference(index.SchemaName, index.TableName)}'.",
                    nameof(ValidationPass),
                    SchemaScopeSeverity.ForReference(model, index.SchemaName), location: index.Location);
                // Stryker disable once statement : ValidateIndex finds nothing to report for an index with no table: its name is always set and its referenced columns are still empty (they are bound later)
                continue;
            }

            // Stryker disable once statement : an index's name is always set (ConstraintNameAssigner) and its referenced columns are still empty here (they are bound later), so the check finds nothing
            ValidateIndex(model, index, table, diagnostics);
        }

        foreach (var function in model.Functions.Values)
        {
            ValidateFunction(function, diagnostics);
        }

        foreach (var view in model.Views.Values)
        {
            // Stryker disable once statement : the parser gives every view a name, so the check finds nothing
            ValidateView(view, diagnostics);
        }

        return model with
        {
            Diagnostics = diagnostics,
        };
    }

    private static void ValidateTable(TableDefinition table, List<SemanticDiagnostic> diagnostics)
    {
        var duplicateColumns = table.Columns
            .Where(static column => !string.IsNullOrWhiteSpace(column.Name))
            .GroupBy(static column => column.Name, Hkmast.Parser.SqlIdentifiers.NameComparer)
            .Where(static grouping => grouping.Count() > 1)
            .Select(static grouping => grouping.Key)
            .ToArray();

        foreach (var duplicateColumn in duplicateColumns)
        {
            AddDiagnostic(diagnostics, $"Table '{table.Key}' contains duplicate column '{duplicateColumn}'.", nameof(ValidationPass), location: table.Location);
        }

        // TODO: Leave type correctness and expression validation to later passes.
    }

    /// <summary>
    /// A column whose <c>-- @renamed-from</c> names a column the table still has is not renamed (G-458, approved 2026-12-19): <c>diff</c> and <c>publish</c> add it and keep
    /// the other, as they would without the annotation, so it is a warning at the column rather than ignored without a word. A partition's columns and a child
    /// table's inherited ones are its parent's, which is warned about where they are written.
    /// </summary>
    private static void WarnRenameOfAKeptColumn(TableDefinition table, List<SemanticDiagnostic> diagnostics)
    {
        if (table.PartitionOfTableName is not null)
        {
            return;
        }

        foreach (var column in table.Columns)
        {
            if (column.InheritedFromTable is not null
                || string.IsNullOrWhiteSpace(column.RenamedFrom)
                || Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(column.RenamedFrom, column.Name)
                || !table.Columns.Any(other => Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(other.Name, column.RenamedFrom)))
            {
                continue;
            }

            AddDiagnostic(
                diagnostics,
                $"The column {DatabaseModel.ShownKey(column.Key)} is marked -- @renamed-from: {column.RenamedFrom}, but the table still has a column {column.RenamedFrom}, so it is not "
                    + $"renamed: diff and publish add {column.Name} and keep {column.RenamedFrom}. Remove the annotation, or the column {column.RenamedFrom}.",
                nameof(ValidationPass),
                SemanticDiagnosticSeverity.Warning,
                column.TypeLocation ?? table.Location);
        }
    }

    private static void ValidateColumn(ColumnDefinition column, List<SemanticDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(column.Name))
        {
            // Stryker disable once all : ColumnPass names every column (the parser always gives one), so this is never reached
            AddDiagnostic(diagnostics, $"Column '{column.Key}' is missing a name.", nameof(ValidationPass), location: column.Location);
        }

        if (string.IsNullOrWhiteSpace(column.RawType))
        {
            AddDiagnostic(diagnostics, $"Column '{column.Key}' is missing a raw type.", nameof(ValidationPass), location: column.Location);
        }

        // TODO: Leave expression normalization and default-expression validation to later passes.
    }

    private static void ValidateConstraint(DatabaseModel model, ConstraintDefinition constraint, TableDefinition table, List<SemanticDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(constraint.Name))
        {
            // Stryker disable once all : ConstraintNameAssigner names every constraint, so this is never reached
            AddDiagnostic(diagnostics, $"Constraint '{constraint.Key}' is missing a name.", nameof(ValidationPass), location: constraint.Location);
        }

        foreach (var columnReference in constraint.PrimaryKeyColumns)
        {
            // Stryker disable once all : a constraint's key and foreign key column lists are empty when this pass runs (DeepConstraintMappingPass fills them later), so this is never reached
            ValidateOwningTableColumn(model, constraint, table, columnReference, "primary key", diagnostics);
        }

        foreach (var columnReference in constraint.UniqueColumns)
        {
            // Stryker disable once all : a constraint's key and foreign key column lists are empty when this pass runs (DeepConstraintMappingPass fills them later), so this is never reached
            ValidateOwningTableColumn(model, constraint, table, columnReference, "unique", diagnostics);
        }

        // Stryker disable once all : a constraint's key and foreign key column lists are empty when this pass runs (DeepConstraintMappingPass fills them later), so this is never reached
        foreach (var referencedColumn in constraint.ForeignKeyReferencedColumns)
        {
            if (string.IsNullOrWhiteSpace(referencedColumn))
            {
                AddDiagnostic(diagnostics, $"Constraint '{constraint.Key}' contains a blank foreign key referenced column.", nameof(ValidationPass), location: constraint.Location);
                continue;
            }

            if (!constraint.ReferencedColumns.Any(candidate => MatchesReference(candidate, referencedColumn)))
            {
                AddDiagnostic(diagnostics, $"Constraint '{constraint.Key}' foreign key column '{referencedColumn}' is missing from the raw dependency list.", nameof(ValidationPass), location: constraint.Location);
            }
        }

        // TODO: Leave CHECK expression validation and foreign key type/action validation to later passes.
    }

    private static void ValidateIndex(DatabaseModel model, IndexDefinition index, TableDefinition table, List<SemanticDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(index.Name))
        {
            // Stryker disable once all : ConstraintNameAssigner names every index, so this is never reached
            AddDiagnostic(diagnostics, $"Index '{index.Key}' is missing a name.", nameof(ValidationPass), location: index.Location);
        }

        foreach (var referencedColumn in index.ReferencedColumns)
        {
            // Stryker disable once all : an index's referenced columns are empty when this pass runs (they are bound later), so this is never reached
            ValidateOwningTableColumn(model, index, table, referencedColumn, "index", diagnostics);
        }

        // TODO: Leave index expression, predicate, and function validation to later passes.
    }

    private static void ValidateFunction(FunctionDefinition function, List<SemanticDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(function.Name))
        {
            // Stryker disable once all : the parser gives every function a name, so this is never reached
            AddDiagnostic(diagnostics, $"Function '{function.Key}' is missing a name.", nameof(ValidationPass), location: function.Location);
        }

        if (string.IsNullOrWhiteSpace(function.Language))
        {
            AddDiagnostic(diagnostics, $"Function '{function.Key}' is missing a language.", nameof(ValidationPass), location: function.Location);
        }

        // TODO: Leave function body and expression validation to later passes.
    }

    private static void ValidateView(ViewDefinition view, List<SemanticDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(view.Name))
        {
            // Stryker disable once all : the parser gives every view a name, so this is never reached
            AddDiagnostic(diagnostics, $"View '{view.Key}' is missing a name.", nameof(ValidationPass), location: view.Location);
        }

        // TODO: Leave view query validation to later passes.
    }

    private static void ValidateOwningTableColumn(
        DatabaseModel model,
        ISemanticNode node,
        TableDefinition table,
        string? reference,
        string referenceKind,
        List<SemanticDiagnostic> diagnostics)
    {
        // Stryker disable once all : called only for key columns and an index's referenced columns, which are empty when this pass runs, so this is never reached
        if (string.IsNullOrWhiteSpace(reference))
        {
            AddDiagnostic(diagnostics, $"{node.Kind} '{DatabaseModel.ShownKey(node.Key)}' contains a blank {referenceKind} column reference.", nameof(ValidationPass), location: node.Location);
            return;
        }

        // Stryker disable once all : called only for key columns and an index's referenced columns, which are empty when this pass runs, so this is never reached
        if (!HasColumn(table, reference))
        {
            AddDiagnostic(
                diagnostics,
                $"{node.Kind} '{DatabaseModel.ShownKey(node.Key)}' references missing column '{reference}' on table '{table.Key}'.",
                nameof(ValidationPass),
                SchemaScopeSeverity.ForReference(model, table.SchemaName), location: node.Location);
        }
    }

    private static bool TryGetOwningTable(DatabaseModel model, string? schemaName, string? tableName, out TableDefinition table)
    {
        table = null!;

        if (string.IsNullOrWhiteSpace(tableName))
        {
            // Stryker disable once boolean : every constraint and index names its table, so this is never reached
            return false;
        }

        var key = DatabaseModel.CreateKey(schemaName, tableName);
        if (model.Tables.TryGetValue(key, out table!))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            return false;
        }

        // Stryker disable once all : the parser gives every constraint and index a schema (DefaultSchema.Apply), so this is never reached
        table = model.Tables.Values.FirstOrDefault(candidate => string.Equals(candidate.Name, tableName, StringComparison.Ordinal))!;
        // Stryker disable once all : the parser gives every constraint and index a schema (DefaultSchema.Apply), so this is never reached
        return table is not null;
    }

    private static bool HasColumn(TableDefinition table, string reference)
    {
        // A key column list holds bare names (a name may have a dot in it, G-376); a reference holds the name as a key writes it.
        var columnName = GetSimpleName(reference);
        // Stryker disable once all : called only from ValidateOwningTableColumn for a reference, which is never reached (see there)
        return table.Columns.Any(column => string.Equals(column.Name, reference, StringComparison.Ordinal) || string.Equals(column.Name, columnName, StringComparison.Ordinal));
    }

    private static bool MatchesReference(string? left, string? right)
        => string.Equals(GetSimpleName(left), GetSimpleName(right), StringComparison.Ordinal);

    private static string GetSimpleName(string? reference)
    {
        // Stryker disable once all : called only for references in key and index column lists, which are empty when this pass runs, so this is never reached
        if (string.IsNullOrWhiteSpace(reference))
        {
            return string.Empty;
        }

        // The last name, without the quotes a key gives a name with a dot in it (G-376).
        Hkmast.Parser.SqlIdentifiers.TrySplitLastKeyPart(reference.Trim(), out _, out var name);
        return name;
    }

    private static string FormatReference(string? schemaName, string? name)
        // Stryker disable once conditional,string : every constraint and index names its table, with a schema (DefaultSchema.Apply), so only the last form is ever used (dropping the schema is caught by ValidationPassSemanticsTests)
        => string.IsNullOrWhiteSpace(name)
            ? "<unknown>"
            : string.IsNullOrWhiteSpace(schemaName)
                ? Hkmast.Parser.SqlIdentifiers.KeyPart(name)
                : DatabaseModel.CreateKey(schemaName, name);

    private static void AddDiagnostic(List<SemanticDiagnostic> diagnostics, string message, string source, SemanticDiagnosticSeverity severity = SemanticDiagnosticSeverity.Error, SemanticLocation? location = null)
        => diagnostics.Add(severity == SemanticDiagnosticSeverity.Warning
            ? SemanticDiagnostics.Warning(message, location, source)
            : SemanticDiagnostics.Error(message, location, source));
}

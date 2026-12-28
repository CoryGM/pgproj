// Step 10 — SemanticBinder (Deep Binding)
// Implement the deep SemanticBinder for the semantic pipeline.
// This pass performs *semantic binding* — converting resolved names and types
// into fully bound semantic references. It runs AFTER TypeResolutionPass and
// BEFORE ExpressionNormalizationPass.
//
// === Goals ===
// 1. Bind resolved references into actual semantic objects:
//      - ResolvedTables        → BoundTables
//      - ResolvedColumns       → BoundColumns
//      - ResolvedTypes         → BoundTypes
//      - ResolvedFunctions     → BoundFunctions
// 2. Bind foreign key relationships:
//      - referenced table
//      - referenced columns
// 3. Bind index column references.
// 4. Bind constraint column references (PK, UNIQUE, CHECK, FK).
// 5. Bind function argument and return types.
// 6. Bind view column references (if exposed).
// 7. Emit diagnostics for binding failures.
// 8. Do NOT:
//      - normalize expressions (ExpressionNormalizationPass)
//      - validate expressions (ValidationPass)
//      - perform type coercion (ExpressionNormalizationPass)
//      - perform dependency correctness validation (DeepDependencyPass)
// 9. SemanticBinder must remain binding‑only.
//
// === Requirements ===
// - Create a SemanticBinder class with:
//       DatabaseModel Execute(DatabaseModel model)
// - For each semantic definition:
//       - Bind table references
//       - Bind column references
//       - Bind type references
//       - Bind function references
//       - Bind foreign key relationships
//       - Bind index column references
//       - Bind constraint column references
//       - Populate BoundTables / BoundColumns / BoundTypes / BoundFunctions
//       - Emit diagnostics for unresolved bindings
// - Add helper methods:
//       - BindTable(string key)
//       - BindColumn(string key)
//       - BindType(string key)
//       - BindFunction(string key)
//       - BindForeignKey(ConstraintDefinition constraint)
//       - BindIndex(IndexDefinition index)
//       - BindConstraint(ConstraintDefinition constraint)
//       - AddDiagnostic(List<SemanticDiagnostic> diagnostics, string message, string source)
//
// === Binding Rules ===
// - Table binding:
//       * resolved key must exist in model.Tables
// - Column binding:
//       * resolved key must exist in owning table.Columns
// - Type binding:
//       * resolved key must exist in model.Types
// - Function binding:
//       * resolved key must exist in model.Functions
// - Foreign key binding:
//       * referenced table must exist
//       * referenced columns must exist on referenced table
// - Index binding:
//       * referenced columns must exist on owning table
// - Constraint binding:
//       * PK/UNIQUE columns must exist on owning table
//       * FK columns must exist on owning table
//       * referenced FK columns must exist on referenced table
//
// === Diagnostics ===
// - Emit errors for unresolved bindings:
//       * missing tables
//       * missing columns
//       * missing types
//       * missing functions
//       * missing referenced FK columns
//       * missing referenced tables
//
// === TODO for deeper semantic handling (later passes) ===
// - Expression normalization (Step 11 — ExpressionNormalizationPass)
// - CHECK expression binding (Step 12)
// - Function body semantic mapping (Step 12)
// - View expression semantic mapping (Step 13)
// - DiffEngine semantic comparison (Step 14)
//
// === Copilot Guidance ===
// Generate scaffolding and initial implementations.
// Focus on semantic binding only.
// Emit diagnostics for unresolved bindings.
// Leave TODO comments for deeper semantic handling.
// Begin by generating SemanticBinder.cs with an Execute() method and stubs for
// BindTable(), BindColumn(), BindType(), BindFunction(), BindForeignKey(),
// BindIndex(), BindConstraint(), and AddDiagnostic().


namespace Hkmast.Semantics;

internal sealed class SemanticBinder
{
    private DatabaseModel _model = DatabaseModel.Empty;
    private SymbolTable _symbolTable = new(DatabaseModel.Empty);
    private List<SemanticDiagnostic> _diagnostics = [];

    // The missing types TypeResolutionPass already reported, by message: the binder does not say the same thing again (G-326).
    private HashSet<string> _reportedMissingTypes = new(StringComparer.Ordinal);
    private ISemanticNode? _currentOwner;
    private TableDefinition? _currentOwningTable;

    public DatabaseModel Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        _model = model;
        _symbolTable = new SymbolTable(model);
        _diagnostics = [];
        _reportedMissingTypes = model.Diagnostics
            .Select(static diagnostic => diagnostic.Message)
            .Where(
                // Stryker disable once string : the set is only asked whether it holds the binder's own message, which always has this text in it
                static message => message.Contains(" references missing type ", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        var tables = model.Tables.Values
            .Select(BindTable)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var views = model.Views.Values
            .Select(BindView)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var functions = model.Functions.Values
            .Select(BindFunction)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var types = model.Types.Values
            .Select(type => (TypeDefinition)BindNode(type))
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var indexes = model.Indexes.Values
            .Select(BindIndex)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var constraints = model.Constraints.Values
            .Select(BindConstraint)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var grants = model.Grants.Values
            .Select(grant => (GrantDefinition)BindNode(grant))
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);

        // The function a trigger, an event trigger, a rule or a policy calls (G-385), or a cast, an operator or an aggregate names (G-505), is held to the same rule as the function
        // a view or a default calls.
        foreach (var node in model.Triggers.Values.Cast<ISemanticNode>()
            .Concat(model.EventTriggers.Values)
            .Concat(model.Rules.Values)
            .Concat(model.Policies.Values)
            .Concat(model.Casts.Values)
            .Concat(model.Operators.Values)
            .Concat(model.Aggregates.Values))
        {
            using var resolving = SchemaElementSearchPath.ResolvingNamesOf(node);
            ResolveFunctionReferences(node);
        }

        // A sequence named in nextval('q') or a regclass literal is looked up along the search path when the statement is created (G-386).
        _diagnostics.AddRange(SequenceLiteralCheck.Check(model));
        _diagnostics.AddRange(SequenceOptionsCheck.Check(model));

        var diagnostics = model.Diagnostics.Concat(_diagnostics).ToList();

        return model with
        {
            Tables = tables,
            Views = views,
            Functions = functions,
            Types = types,
            Indexes = indexes,
            Constraints = constraints,
            Grants = grants,
            Diagnostics = diagnostics,
        };
    }

    private TableDefinition BindTable(TableDefinition table)
    {
        var boundColumns = table.Columns
            .Select(column => BindColumn(column, table))
            .ToArray();

        var boundNode = (TableDefinition)BindNode(table, table);

        // TODO: Bind column default expressions once richer expression semantics are available.
        return boundNode with
        {
            Columns = boundColumns,
        };
    }

    private ColumnDefinition BindColumn(ColumnDefinition column, TableDefinition owningTable)
    {
        // TODO: Bind column default expressions and generated expressions against the resolved symbol table.
        return (ColumnDefinition)BindNode(column, owningTable);
    }

    private ViewDefinition BindView(ViewDefinition view)
    {
        // TODO: Bind view SELECT expressions, joins, and predicates against resolved semantic symbols.
        return (ViewDefinition)BindNode(view);
    }

    private FunctionDefinition BindFunction(FunctionDefinition function)
    {
        // TODO: Bind function bodies against resolved table, column, type, and function symbols.
        return (FunctionDefinition)BindNode(function);
    }

    private IndexDefinition BindIndex(IndexDefinition index)
    {
        var owningTable = ResolveOwningTable(index.SchemaName, index.TableName);
        var boundIndex = (IndexDefinition)BindNode(index, owningTable);

        BindIndex(index, owningTable, boundIndex.ResolvedColumns);

        // TODO: Bind index expressions and predicate clauses once deeper index metadata is modeled.
        return boundIndex;
    }

    private ConstraintDefinition BindConstraint(ConstraintDefinition constraint)
    {
        var owningTable = ResolveOwningTable(constraint.SchemaName, constraint.TableName);
        var boundConstraint = (ConstraintDefinition)BindNode(constraint, owningTable);

        BindConstraint(boundConstraint, owningTable);
        BindForeignKey(boundConstraint);

        // TODO: Bind constraint expressions once richer constraint semantics are modeled.
        return boundConstraint;
    }

    private ISemanticNode BindNode(ISemanticNode node, TableDefinition? owningTable = null)
    {
        var previousOwner = _currentOwner;
        var previousOwningTable = _currentOwningTable;

        _currentOwner = node;
        _currentOwningTable = owningTable;

        // An element of CREATE SCHEMA s finds the names it writes in s first (G-415).
        using var resolving = SchemaElementSearchPath.ResolvingNamesOf(node);
        try
        {
            var resolvedTables = ResolveTableReferences(node);
            var resolvedColumns = ResolveColumnReferences(node);
            var resolvedTypes = ResolveTypeReferences(node);
            var resolvedFunctions = ResolveFunctionReferences(node);

            return node switch
            {
                TableDefinition table => table with
                {
                    ResolvedTables = resolvedTables.Nodes,
                    ResolvedColumns = resolvedColumns.Nodes,
                    ResolvedTypes = resolvedTypes.Nodes,
                    ResolvedFunctions = resolvedFunctions.Nodes,
                },
                ColumnDefinition column => column with
                {
                    ResolvedTables = resolvedTables.Nodes,
                    ResolvedColumns = resolvedColumns.Nodes,
                    ResolvedTypes = resolvedTypes.Nodes,
                    ResolvedFunctions = resolvedFunctions.Nodes,
                },
                ViewDefinition view => view with
                {
                    ResolvedTables = resolvedTables.Nodes,
                    ResolvedColumns = resolvedColumns.Nodes,
                    ResolvedTypes = resolvedTypes.Nodes,
                    ResolvedFunctions = resolvedFunctions.Nodes,
                },
                FunctionDefinition function => function with
                {
                    ResolvedTables = resolvedTables.Nodes,
                    ResolvedColumns = resolvedColumns.Nodes,
                    ResolvedTypes = resolvedTypes.Nodes,
                    ResolvedFunctions = resolvedFunctions.Nodes,
                },
                TypeDefinition type => type with
                {
                    ResolvedTables = resolvedTables.Nodes,
                    ResolvedColumns = resolvedColumns.Nodes,
                    ResolvedTypes = resolvedTypes.Nodes,
                    ResolvedFunctions = resolvedFunctions.Nodes,
                },
                IndexDefinition index => index with
                {
                    ResolvedTables = resolvedTables.Nodes,
                    ResolvedColumns = resolvedColumns.Nodes,
                    ResolvedTypes = resolvedTypes.Nodes,
                    ResolvedFunctions = resolvedFunctions.Nodes,
                },
                ConstraintDefinition constraint => constraint with
                {
                    ResolvedTables = resolvedTables.Nodes,
                    ResolvedColumns = resolvedColumns.Nodes,
                    ResolvedTypes = resolvedTypes.Nodes,
                    ResolvedFunctions = resolvedFunctions.Nodes,
                },
                GrantDefinition grant => grant with
                {
                    ResolvedTables = resolvedTables.Nodes,
                    ResolvedColumns = resolvedColumns.Nodes,
                    ResolvedTypes = resolvedTypes.Nodes,
                    ResolvedFunctions = resolvedFunctions.Nodes,
                },
                _ => node,
            };
        }
        // Stryker disable once block : no call binds a node inside another, and every read of these fields is inside a BindNode call that has just set them
        finally
        {
            _currentOwner = previousOwner;
            _currentOwningTable = previousOwningTable;
        }
    }

    private ResolvedReferenceSet<TableDefinition> ResolveTableReferences(ISemanticNode owner)
    {
        var nodes = new List<TableDefinition>();
        var seenKeys = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var reference in owner.ReferencedTables)
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                continue;
            }

            var trimmedReference = reference.Trim();
            if (PostgreSqlSystemReferences.IsBuiltInRelation(trimmedReference))
            {
                continue;
            }

            var resolvedNode = BindTable(trimmedReference) ?? ResolveTable(owner.SchemaName, trimmedReference);
            if (resolvedNode is not null)
            {
                if (seenKeys.Add(resolvedNode.Key))
                {
                    nodes.Add(resolvedNode);
                }

                continue;
            }

            if (owner is IndexDefinition && _model.FindMaterializedView(owner.SchemaName, trimmedReference) is not null)
            {
                // The relation an index is on may be a materialized view (G-171).
                continue;
            }

            if (_model.FindSequence(owner.SchemaName, trimmedReference) is not null)
            {
                // A query may read a sequence as a relation (G-231); the dependency analyzer orders it after the sequence.
                continue;
            }

            if (owner is TableDefinition likeTable && IsLikeSourceView(likeTable, trimmedReference))
            {
                // PostgreSQL copies a view's or a materialized view's columns with LIKE; TableLikeExpander warns that hkmast cannot know them (G-474).
                continue;
            }

            if (owner is ConstraintDefinition constraint && IsForeignKeyTarget(constraint, trimmedReference))
            {
                // A foreign key's own table is reported by DeepConstraintMappingPass, as a missing foreign key table (G-325).
                continue;
            }

            AddDiagnostic(
                _diagnostics,
                $"{owner.Kind} '{DatabaseModel.ShownKey(owner.Key)}' references missing table '{trimmedReference}'.",
                nameof(SemanticBinder),
                SchemaScopeSeverity.ForReference(_model, SchemaScopeSeverity.SchemaOfObjectReference(trimmedReference)),
                PlaceOfTable(owner, trimmedReference));
        }

        return new ResolvedReferenceSet<TableDefinition>(nodes.ToArray());
    }

    /// <summary>Whether <paramref name="reference"/> names the table <paramref name="constraint"/>, a foreign key, references.</summary>
    private static bool IsForeignKeyTarget(ConstraintDefinition constraint, string reference)
    {
        if (string.IsNullOrWhiteSpace(constraint.ForeignKeyReferencedTable))
        {
            return false;
        }

        var comparer = Hkmast.Parser.SqlIdentifiers.NameComparer;
        var schema = constraint.ForeignKeyReferencedSchemaName ?? constraint.SchemaName;
        return comparer.Equals(reference, Hkmast.Parser.SqlIdentifiers.KeyPart(constraint.ForeignKeyReferencedTable))
            || (!string.IsNullOrWhiteSpace(schema) && comparer.Equals(reference, DatabaseModel.CreateKey(schema, constraint.ForeignKeyReferencedTable)));
    }

        private ResolvedReferenceSet<ColumnDefinition> ResolveColumnReferences(ISemanticNode owner)
    {
        var nodes = new List<ColumnDefinition>();
        var seenKeys = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var reference in owner.ReferencedColumns)
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                continue;
            }

            var trimmedReference = reference.Trim();
            ColumnDefinition? resolvedNode;
            if (_currentOwningTable is not null && NamesOnlyItsOwnTable(owner))
            {
                // An index or a CHECK sees only its own table (G-470): a bare name is that table's column, the table itself (a whole-row
                // reference) or a system column, and a qualified name is that table's column. Anything else is missing, as in PostgreSQL;
                // another table's column of the same name is not it.
                if (IsWholeRowOrSystemColumn(_currentOwningTable, trimmedReference))
                {
                    continue;
                }

                resolvedNode = ResolveOwnColumn(_currentOwningTable, owner.SchemaName, trimmedReference);
                if (owner is ConstraintDefinition && resolvedNode is not null && !_currentOwningTable.Columns.Any(column => string.Equals(column.Key, resolvedNode.Key, StringComparison.Ordinal)))
                {
                    resolvedNode = null;
                }

                // Each name is reported once: a CHECK's by ExpressionSemanticBindingPass, which binds its tree, and a qualified name in an index by
                // DeepIndexExpressionPass. In an index, a qualified name found on another table is kept, and BindIndex reports it as not the table's.
                if (resolvedNode is null
                    && (owner is ConstraintDefinition { CheckExpressionNode: not null }
                        || (owner is IndexDefinition && Hkmast.Parser.SqlIdentifiers.FirstSeparator(trimmedReference) >= 0)))
                {
                    continue;
                }
            }
            else
            {
                // An unqualified name is the owning table's column first (G-229).
                resolvedNode = _currentOwningTable is not null && Hkmast.Parser.SqlIdentifiers.FirstSeparator(trimmedReference) < 0
                    ? ResolveColumn(owner.SchemaName, trimmedReference)
                    : BindColumn(trimmedReference) ?? ResolveColumn(owner.SchemaName, trimmedReference);
            }

            if (resolvedNode is not null)
            {
                if (seenKeys.Add(resolvedNode.Key))
                {
                    nodes.Add(resolvedNode);
                }

                continue;
            }

            if (owner is IndexDefinition indexOwner && _model.FindMaterializedView(indexOwner.SchemaName, indexOwner.TableName) is not null)
            {
                // The columns of a materialized view are its query's output columns, which are not modeled (G-171).
                continue;
            }

            AddDiagnostic(
                _diagnostics,
                $"{owner.Kind} '{DatabaseModel.ShownKey(owner.Key)}' references missing column '{trimmedReference}'.",
                nameof(SemanticBinder),
                SchemaScopeSeverity.ForReference(_model, SchemaScopeSeverity.SchemaOfColumnReference(trimmedReference)),
                owner.Location);
        }

        return new ResolvedReferenceSet<ColumnDefinition>(nodes.ToArray());
    }

    private static bool NamesOnlyItsOwnTable(ISemanticNode owner)
        => owner is IndexDefinition || (owner is ConstraintDefinition constraint && string.IsNullOrWhiteSpace(constraint.ForeignKeyReferencedTable));

    private static bool IsWholeRowOrSystemColumn(TableDefinition table, string reference)
        => PostgreSqlSystemReferences.IsSystemColumn(reference)
            || Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(reference, Hkmast.Parser.SqlIdentifiers.KeyPart(table.Name));

    private ColumnDefinition? ResolveOwnColumn(TableDefinition table, string? schemaName, string reference)
    {
        if (Hkmast.Parser.SqlIdentifiers.FirstSeparator(reference) < 0)
        {
            return table.Columns.FirstOrDefault(candidate => string.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(candidate.Name), reference, StringComparison.Ordinal));
        }

        return TryResolveQualifiedColumn(schemaName, reference, out var column) ? column : null;
    }

    /// <summary>
    /// The functions <paramref name="owner"/> calls. A policy's expressions (their subqueries too) and a trigger's <c>WHEN</c> condition are not read into
    /// <see cref="ISemanticNode.ReferencedFunctions"/> by an earlier pass, so they are read here, from their trees, for the check alone (G-385).
    /// </summary>
    private IEnumerable<string> FunctionReferencesOf(ISemanticNode owner)
    {
        var trees = owner switch
        {
            PolicyDefinition { DeclarationNode: Hkmast.Parser.PolicyNode policy } => new[] { policy.UsingExpressionAst, policy.WithCheckExpressionAst },
            TriggerDefinition { DeclarationNode: Hkmast.Parser.TriggerNode trigger } => new[] { trigger.WhenConditionAst },
            _ => [],
        };

        // Stryker disable once block : every pass that writes ReferencedFunctions keeps each name once, so the Distinct below changes nothing when no trees add names
        if (trees.Length == 0)
        {
            return owner.ReferencedFunctions;
        }

        var names = owner is PolicyDefinition
            ? ExpressionReferences.OfQueries(_model, owner.SchemaName, trees)
            : ExpressionReferences.Of(_model, owner.SchemaName, trees);
        return owner.ReferencedFunctions.Concat(names.Functions).Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer);
    }

    private ResolvedReferenceSet<FunctionDefinition> ResolveFunctionReferences(ISemanticNode owner)
    {
        var nodes = new List<FunctionDefinition>();
        var seenKeys = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var reference in FunctionReferencesOf(owner))
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                continue;
            }

            var trimmedReference = reference.Trim();
            var resolvedNode = BindFunction(trimmedReference) ?? ResolveFunction(owner.SchemaName, trimmedReference);
            if (resolvedNode is not null)
            {
                if (seenKeys.Add(resolvedNode.Key))
                {
                    nodes.Add(resolvedNode);
                }

                continue;
            }

            // An aggregate is not a FunctionDefinition, but it is a function a call can name: resolved, with an edge in the dependency graph (G-130).
            if (AggregateReferences.Find(_model, owner.SchemaName, trimmedReference).Count > 0)
            {
                continue;
            }

            // A PostgreSQL built-in is not a project object: no edge, and not a missing reference (G-51).
            if (BuiltInFunctions.IsBuiltIn(trimmedReference))
            {
                continue;
            }

            AddDiagnostic(
                _diagnostics,
                $"{owner.Kind} '{DatabaseModel.ShownKey(owner.Key)}' references missing function '{trimmedReference}'.",
                nameof(SemanticBinder),
                SchemaScopeSeverity.Lenient(
                    BuiltInFunctions.MissingFunctionSeverity(_model),
                    SchemaScopeSeverity.ForReference(_model, SchemaScopeSeverity.SchemaOfObjectReference(trimmedReference))),
                owner.Location);
        }

        return new ResolvedReferenceSet<FunctionDefinition>(nodes.ToArray());
    }

    private ResolvedReferenceSet<TypeDefinition> ResolveTypeReferences(ISemanticNode owner)
    {
        var nodes = new List<TypeDefinition>();
        var seenKeys = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var reference in owner.ReferencedTypes)
        {
            if (string.IsNullOrWhiteSpace(reference))
            {
                continue;
            }

            var trimmedReference = reference.Trim();
            var resolvedType = BindType(trimmedReference) ?? ResolveType(owner.SchemaName, trimmedReference);
            if (resolvedType is not null)
            {
                if (seenKeys.Add(resolvedType.Key))
                {
                    nodes.Add(resolvedType);
                }

                continue;
            }

            var message = $"{owner.Kind} '{DatabaseModel.ShownKey(owner.Key)}' references missing type '{trimmedReference}'.";
            if (!IsKnownBuiltInType(trimmedReference) && !IsRowType(owner.SchemaName, trimmedReference)
                && MultirangeTypes.FindRange(_model, owner.SchemaName, trimmedReference) is null
                && !_reportedMissingTypes.Contains(message)
                && !IsColumnType(owner, trimmedReference))
            {
                AddDiagnostic(
                    _diagnostics,
                    message,
                    nameof(SemanticBinder),
                    SchemaScopeSeverity.ForReference(_model, SchemaScopeSeverity.SchemaOfObjectReference(trimmedReference)),
                    PlaceOfType(owner, trimmedReference));
            }
        }

        return new ResolvedReferenceSet<TypeDefinition>(nodes.ToArray());
    }

    /// <summary>Whether <paramref name="reference"/> is one of <paramref name="table"/>'s <c>LIKE</c> sources and names a view or a materialized view.</summary>
    private bool IsLikeSourceView(TableDefinition table, string reference)
        => table.LikeClauses.Any(like => string.Equals(DatabaseModel.CreateKey(like.SchemaName, like.Name), reference, StringComparison.Ordinal))
            && _model.TryGetView(reference, out var view)
            && view is not null;

    /// <summary>Whether <paramref name="reference"/> is a type one of <paramref name="owner"/>'s columns names: the column reports it, not its table (G-326).</summary>
    private static bool IsColumnType(ISemanticNode owner, string reference)
        => owner is TableDefinition table
            && table.Columns.Any(column => column.ReferencedTypes.Contains(reference, Hkmast.Parser.SqlIdentifiers.NameComparer));

    /// <summary>
    /// A table or view name is also a type (its row type), so <c>RETURNS SETOF public.orders</c> or a parameter of a
    /// table's row type is a valid type reference rather than a missing type (G-50).
    /// </summary>
    private bool IsRowType(string? schemaName, string reference)
    {
        if (BindTable(reference) is not null || ResolveTable(schemaName, reference) is not null)
        {
            return true;
        }

        // Stryker disable once logical : TryGetView is true only for a view the model holds, never null, and leaves view null when it is false
        if (_model.TryGetView(reference, out var view) && view is not null)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(schemaName)
            && _model.TryGetView(DatabaseModel.QualifyKey(schemaName, reference), out view)
            && view is not null;
    }

    private bool IsKnownBuiltInType(string typeReference)
    {
        if (string.IsNullOrWhiteSpace(typeReference))
        {
            // Stryker disable once boolean : ResolveTypeReferences skips a blank reference before it asks
            return false;
        }

        // A built-in type is in pg_catalog, which NormalizeTypeReference has already taken off: a name qualified by any other schema (public.int4,
        // app.text) is that schema's type or none, as in PostgreSQL, and is reported missing when the schema has no such type (G-473).
        var normalizedReference = NormalizeTypeReference(typeReference);
        if (Hkmast.Parser.SqlIdentifiers.FirstSeparator(normalizedReference) >= 0)
        {
            return false;
        }

        return _symbolTable.IsKnownBuiltInType(normalizedReference);
    }

    private static string NormalizeTypeReference(string typeReference)
    {
        var normalized = typeReference.Trim();
        while (normalized.EndsWith("[]", StringComparison.Ordinal))
        {
            normalized = normalized[..^2].TrimEnd();
        }

        var typeModifierIndex = normalized.IndexOf('(');
        if (typeModifierIndex >= 0)
        {
            normalized = normalized[..typeModifierIndex].TrimEnd();
        }

        normalized = string.Join(' ', normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        const string pgCatalogPrefix = "pg_catalog.";
        // Stryker disable once block : both lookups after this drop the schema anyway: SymbolTable strips pg_catalog. itself, and the simple name has no schema
        if (normalized.StartsWith(pgCatalogPrefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[pgCatalogPrefix.Length..];
        }

        return normalized;
    }

    private TableDefinition? BindTable(string key)
        // Stryker disable once logical,equality : a found table is never null; and with this lookup made to fail, each caller tries ResolveTable next, which starts with the same lookup
        => _model.TryGetTable(key, out var table) && table is not null ? table : null;

    private ColumnDefinition? BindColumn(string key)
        // Stryker disable once logical,equality : a found column is never null; and with this lookup made to fail, the caller tries ResolveColumn next, which starts with the same lookup for a name it does not first look for in the owning table
        => _symbolTable.TryGetColumn(key, out var column) && column is not null ? column : null;

    private TypeDefinition? BindType(string key)
        // Stryker disable once logical,equality : a found type is never null; and with this lookup made to fail, the caller tries ResolveType next, which starts with the same lookup
        => _model.TryGetType(key, out var type) && type is not null ? type : null;

    private FunctionDefinition? BindFunction(string key)
        // Stryker disable once logical,equality : a found function is never null; and with this lookup made to fail, the caller tries FunctionReferences.Resolve next, which starts with the same lookup
        => _model.TryGetFunction(key, out var function) && function is not null ? function : null;

    private void BindForeignKey(ConstraintDefinition constraint)
    {
        if (string.IsNullOrWhiteSpace(constraint.ForeignKeyReferencedTable))
        {
            return;
        }

        // The referenced table's own schema, as DeepConstraintMappingPass resolves it (G-486): with the constraint's schema, a.c REFERENCES b.p looked at a.p.
        var referencedTable = ResolveTable(constraint.ForeignKeyReferencedSchemaName ?? constraint.SchemaName, constraint.ForeignKeyReferencedTable);
        if (referencedTable is null)
        {
            // DeepConstraintMappingPass reports a missing foreign key table once, schema-qualified, at its name; reporting it here as well said it three
            // times, once without its schema (G-325).
            return;
        }

        foreach (var referencedColumnName in constraint.ForeignKeyReferencedColumns)
        {
            if (string.IsNullOrWhiteSpace(referencedColumnName))
            {
                continue;
            }

            if (!referencedTable.Columns.Any(column => string.Equals(column.Name, referencedColumnName, StringComparison.Ordinal)))
            {
                AddDiagnostic(
                    _diagnostics,
                    $"Constraint '{constraint.Key}' references missing foreign key column '{referencedColumnName}' on table '{referencedTable.Key}'.",
                    nameof(SemanticBinder),
                    SchemaScopeSeverity.ForReference(_model, referencedTable.SchemaName),
                    constraint.Location);
            }
        }
    }

    private void BindIndex(IndexDefinition index, TableDefinition? owningTable, IReadOnlyList<ColumnDefinition> boundColumns)
    {
        if (owningTable is null && !string.IsNullOrEmpty(index.TableName) && _model.FindMaterializedView(index.SchemaName, Hkmast.Parser.SqlIdentifiers.KeyPart(index.TableName)) is not null)
        {
            // An index on a materialized view (G-171): its columns are the view's output columns, which are not modeled as columns.
            return;
        }

        if (owningTable is null)
        {
            AddDiagnostic(
                _diagnostics,
                $"Index '{index.Key}' references missing owning table '{index.TableName ?? "<null>"}'.",
                nameof(SemanticBinder),
                SchemaScopeSeverity.ForReference(_model, index.SchemaName),
                index.Location);
            return;
        }

        foreach (var boundColumn in boundColumns)
        {
            if (!owningTable.Columns.Any(column => string.Equals(column.Key, boundColumn.Key, StringComparison.Ordinal)))
            {
                AddDiagnostic(_diagnostics, $"Index '{index.Key}' binds column '{boundColumn.Key}' that does not belong to table '{owningTable.Key}'.", nameof(SemanticBinder), location: index.Location);
            }
        }
    }

    private void BindConstraint(ConstraintDefinition constraint, TableDefinition? owningTable)
    {
        if (owningTable is null)
        {
            AddDiagnostic(
                _diagnostics,
                $"Constraint '{constraint.Key}' references missing owning table '{constraint.TableName ?? "<null>"}'.",
                nameof(SemanticBinder),
                SchemaScopeSeverity.ForReference(_model, constraint.SchemaName),
                constraint.Location);
            return;
        }

        BindConstraintColumns(constraint, owningTable, constraint.PrimaryKeyColumns, "primary key");
        BindConstraintColumns(constraint, owningTable, constraint.UniqueColumns, "unique");
    }

    private void BindConstraintColumns(
        ConstraintDefinition constraint,
        TableDefinition owningTable,
        IEnumerable<string> columnNames,
        string constraintKind)
    {
        foreach (var columnName in columnNames)
        {
            if (string.IsNullOrWhiteSpace(columnName))
            {
                continue;
            }

            if (!owningTable.Columns.Any(column => string.Equals(column.Name, columnName, StringComparison.Ordinal)))
            {
                AddDiagnostic(
                    _diagnostics,
                    $"Constraint '{constraint.Key}' references missing {constraintKind} column '{columnName}' on table '{owningTable.Key}'.",
                    nameof(SemanticBinder),
                    SchemaScopeSeverity.ForReference(_model, owningTable.SchemaName),
                    constraint.Location);
            }
        }
    }

    private TableDefinition? ResolveTable(string? schemaName, string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return null;
        }

        var trimmedReference = rawName.Trim();
        // Stryker disable once logical : TryGetTable is true only for a table the model holds, never null
        if (_model.TryGetTable(trimmedReference, out var directMatch) && directMatch is not null)
        {
            return directMatch;
        }

        if (!string.IsNullOrWhiteSpace(schemaName)
            && _model.TryGetTable(DatabaseModel.QualifyKey(schemaName, trimmedReference), out var scopedMatch)
            && scopedMatch is not null)
        {
            return scopedMatch;
        }

        return _model.Tables.Values.FirstOrDefault(candidate => string.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(candidate.Name), trimmedReference, StringComparison.Ordinal));
    }

    private ColumnDefinition? ResolveColumn(string? schemaName, string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return null;
        }

        var trimmedReference = rawName.Trim();

        // An unqualified name in an index, constraint, or other object on a table is that table's column (G-229). The symbol table, looked at first, could
        // return another table's column of the same name, and build then refused a valid index.
        if (_currentOwningTable is not null && Hkmast.Parser.SqlIdentifiers.FirstSeparator(trimmedReference) < 0
            && _currentOwningTable.Columns.FirstOrDefault(candidate => string.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(candidate.Name), trimmedReference, StringComparison.Ordinal)) is { } ownColumn)
        {
            return ownColumn;
        }

        // Stryker disable once logical,equality,block : this lookup is reached only for a bare name its owning table lacks (callers make it first otherwise), and a name the symbol table holds is then one column's, which the last fallback finds by the same name
        if (_symbolTable.TryGetColumn(trimmedReference, out var directMatch) && directMatch is not null)
        {
            return directMatch;
        }

        if (TryResolveQualifiedColumn(schemaName, trimmedReference, out var qualifiedMatch))
        {
            return qualifiedMatch;
        }

        if (_currentOwningTable is not null)
        {
            var owningMatch = _currentOwningTable.Columns.FirstOrDefault(candidate => string.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(candidate.Name), trimmedReference, StringComparison.Ordinal));
            // Stryker disable once block : the owning table's columns were looked for under the same name at the top, for every name this can match (a bare one), so nothing is found here
            if (owningMatch is not null)
            {
                return owningMatch;
            }
        }

        return _model.Tables.Values
            .SelectMany(static table => table.Columns)
            .FirstOrDefault(candidate => string.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(candidate.Name), trimmedReference, StringComparison.Ordinal));
    }

    private TypeDefinition? ResolveType(string? schemaName, string rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return null;
        }

        var trimmedReference = rawName.Trim();
        // Stryker disable once logical,equality : TryGetType is true only for a type the model holds, never null; and ResolveType is called only after BindType made this lookup and failed
        if (_model.TryGetType(trimmedReference, out var directMatch) && directMatch is not null)
        {
            return directMatch;
        }

        if (!string.IsNullOrWhiteSpace(schemaName)
            && _model.TryGetType(DatabaseModel.QualifyKey(schemaName, trimmedReference), out var scopedMatch)
            && scopedMatch is not null)
        {
            return scopedMatch;
        }

        return _model.Types.Values.FirstOrDefault(candidate => string.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(candidate.Name), trimmedReference, StringComparison.Ordinal));
    }

    // A schema-qualified reference (public.bump) used to match nothing here, because the fallback compared the bare declared
    // name with the whole reference (G-54).
    private FunctionDefinition? ResolveFunction(string? schemaName, string rawName)
        => FunctionReferences.Resolve(_model, schemaName, rawName);

    // The owning table's name is a bare name; it is looked for as a reference writes it, a name with a dot in it quoted (G-376).
    // An index's or a constraint's table is in its schema, and only there (G-470): a table of the same name in another schema is not it.
    private TableDefinition? ResolveOwningTable(string? schemaName, string? tableName)
        => string.IsNullOrEmpty(tableName)
            ? null
            : !string.IsNullOrWhiteSpace(schemaName)
                ? (_model.TryGetTable(DatabaseModel.QualifyKey(schemaName, Hkmast.Parser.SqlIdentifiers.KeyPart(tableName)), out var table) ? table : null)
                : ResolveTable(schemaName, Hkmast.Parser.SqlIdentifiers.KeyPart(tableName));

    private bool TryResolveQualifiedColumn(string? schemaName, string rawName, out ColumnDefinition? column)
    {
        column = null;

        // The last dot outside quotes: a name with a dot in it is quoted in a reference (G-376).
        var separatorIndex = Hkmast.Parser.SqlIdentifiers.LastSeparator(rawName);
        if (separatorIndex <= 0 ||
            // Stryker disable once arithmetic : a separator at the very end, or past it, never occurs: a reference does not end with a dot
            separatorIndex >= rawName.Length - 1)
        {
            return false;
        }

        var qualifier = rawName[..separatorIndex].Trim();
        var columnName = Hkmast.Parser.SqlIdentifiers.Unquote(rawName[(separatorIndex + 1)..].Trim());

        var table = ResolveTable(schemaName, qualifier);
        if (table is not null)
        {
            column = table.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, columnName, StringComparison.Ordinal));
            if (column is not null)
            {
                return true;
            }
        }

        column = _model.Tables.Values
            .Where(candidate => string.Equals(candidate.SchemaName, Hkmast.Parser.SqlIdentifiers.Unquote(qualifier), StringComparison.Ordinal))
            .SelectMany(static candidate => candidate.Columns)
            .FirstOrDefault(candidate => string.Equals(candidate.Name, columnName, StringComparison.Ordinal));

        // Stryker disable once equality : only a reference qualified by a schema alone gets here with a column found, and no pass writes one; for any other no column is found, and true or false then both make the caller return null
        return column is not null;
    }

    private static void AddDiagnostic(List<SemanticDiagnostic> diagnostics, string message, string source, SemanticDiagnosticSeverity severity = SemanticDiagnosticSeverity.Error, SemanticLocation? location = null)
        => diagnostics.Add(severity == SemanticDiagnosticSeverity.Warning
            ? SemanticDiagnostics.Warning(message, location, source)
            : SemanticDiagnostics.Error(message, location, source));

    /// <summary>Where a missing table is named (G-309e): a foreign key's referenced table where it is written, else the object that names it.</summary>
    private static SemanticLocation? PlaceOfTable(ISemanticNode owner, string reference)
        => owner is ConstraintDefinition { ReferencedTableLocation: { } named } constraint
            && ForeignKeyNames(constraint).Contains(reference, Hkmast.Parser.SqlIdentifiers.NameComparer)
                ? named
                : owner.Location;

    private static IEnumerable<string> ForeignKeyNames(ConstraintDefinition constraint)
    {
        if (string.IsNullOrWhiteSpace(constraint.ForeignKeyReferencedTable))
        {
            yield break;
        }

        // Stryker disable once statement : every name this yields is one IsForeignKeyTarget skipped before a missing table is reported, so no reported name is ever found among them
        yield return Hkmast.Parser.SqlIdentifiers.KeyPart(constraint.ForeignKeyReferencedTable);
        if (!string.IsNullOrWhiteSpace(constraint.ForeignKeyReferencedSchemaName))
        {
            // Stryker disable once statement : every name this yields is one IsForeignKeyTarget skipped before a missing table is reported, so no reported name is ever found among them
            yield return DatabaseModel.CreateKey(constraint.ForeignKeyReferencedSchemaName, constraint.ForeignKeyReferencedTable);
        }
    }

    private static SemanticLocation? PlaceOfType(ISemanticNode owner, string reference) => SemanticPlaces.OfType(owner, reference);

    private sealed record ResolvedReferenceSet<TNode>(IReadOnlyList<TNode> Nodes)
        where TNode : class, ISemanticNode;
}

internal sealed class SymbolTable
{
    // Built-in type names as the parser gives them: an unquoted name is already folded to lower case, so they are matched exactly, as
    // PostgreSQL matches them. A quoted name with a capital ("Name", "Date") is never a built-in (G-275).
    private static readonly HashSet<string> BuiltInTypeNames = new(StringComparer.Ordinal)
    {
        "bigint",
        "bigserial",
        "bit",
        "bool",
        "boolean",
        "box",
        "bytea",
        "char",
        "character",
        "character varying",
        "cidr",
        "date",
        "decimal",
        "double precision",
        "inet",
        "int",
        "int2",
        "int4",
        "int8",
        "integer",
        "interval",
        "json",
        "jsonb",
        "line",
        "lseg",
        "macaddr",
        "money",
        "numeric",
        "path",
        "pg_lsn",
        "point",
        "polygon",
        "real",
        "serial",
        "smallint",
        "smallserial",
        "text",
        "time",
        "timetz",
        "timestamp",
        "timestamptz",
        "tsquery",
        "tsvector",
        "txid_snapshot",
        "uuid",
        "varchar",
        "xml",

        // PostgreSQL's internal names for the SQL-standard spellings above (libpg_query emits these, so
        // "double precision" arrives as float8, "char(3)" as bpchar, and "bit varying" as varbit) (G-48).
        "bpchar",
        "float4",
        "float8",
        "varbit",

        // Further built-in base types.
        "cid",
        "circle",
        "datemultirange",
        "int2vector",
        "int4multirange",
        "int8multirange",
        "jsonpath",
        "macaddr8",
        "name",
        "nummultirange",
        "oid",
        "oidvector",
        "pg_snapshot",
        "regclass",
        "regconfig",
        "regdictionary",
        "regnamespace",
        "regoper",
        "regoperator",
        "regproc",
        "regprocedure",
        "regrole",
        "regtype",
        "tid",
        "xid",
        "xid8",

        // Pseudo-types, valid in routine signatures (RETURNS trigger, RETURNS void, ...) (G-50).
        "any",
        "anyarray",
        "anycompatible",
        "anycompatiblearray",
        "anycompatiblemultirange",
        "anycompatiblenonarray",
        "anycompatiblerange",
        "anyelement",
        "anyenum",
        "anymultirange",
        "anynonarray",
        "anyrange",
        "cstring",
        "event_trigger",
        "fdw_handler",
        "index_am_handler",
        "internal",
        "language_handler",
        "opaque",
        "record",
        "table_am_handler",
        "trigger",
        "tsm_handler",
        "unknown",
        "void",

        // The range and multirange types, and the spellings of the time types with their zone, once kept in separate lists by TypeResolutionPass and
        // SemanticBinder, so the built-in tests disagreed (G-473). pg_query writes a time type as its catalog name (timetz, timestamptz), so the long
        // spellings are only met when a name reaches here another way.
        "bit varying",
        "daterange",
        "int4range",
        "int8range",
        "numrange",
        "time with time zone",
        "time without time zone",
        "timestamp with time zone",
        "timestamp without time zone",
        "tsmultirange",
        "tsrange",
        "tstzmultirange",
        "tstzrange",
    };

    private readonly Dictionary<string, TableDefinition> _tables = new(Hkmast.Parser.SqlIdentifiers.NameComparer);
    private readonly Dictionary<string, ColumnDefinition> _columns = new(Hkmast.Parser.SqlIdentifiers.NameComparer);
    private readonly Dictionary<string, FunctionDefinition> _functions = new(Hkmast.Parser.SqlIdentifiers.NameComparer);
    private readonly Dictionary<string, TypeDefinition> _types = new(Hkmast.Parser.SqlIdentifiers.NameComparer);

    public SymbolTable(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        Populate(model);
    }

    public bool TryGetTable(string key, out TableDefinition? table)
        => _tables.TryGetValue(NormalizeKey(key), out table);

    public bool TryGetColumn(string key, out ColumnDefinition? column)
        => _columns.TryGetValue(NormalizeKey(key), out column);

    public bool TryGetFunction(string key, out FunctionDefinition? function)
        => _functions.TryGetValue(NormalizeKey(key), out function);

    public bool TryGetType(string key, out TypeDefinition? type)
        => _types.TryGetValue(NormalizeKey(key), out type);

    public bool TryGetTable(ISemanticNode owner, string reference, out TableDefinition? table)
        => TryResolve(owner, reference, TryGetTable, out table);

    public bool TryGetColumn(ISemanticNode owner, string reference, out ColumnDefinition? column)
        => TryResolve(owner, reference, TryGetColumn, out column);

    public bool TryGetFunction(ISemanticNode owner, string reference, out FunctionDefinition? function)
        => TryResolve(owner, reference, TryGetFunction, out function);

    public bool TryGetType(ISemanticNode owner, string reference, out TypeDefinition? type)
        => TryResolve(owner, reference, TryGetType, out type);

    public TableDefinition? ResolveTable(ISemanticNode owner, string reference)
        => TryGetTable(owner, reference, out var table) ? table : null;

    public ColumnDefinition? ResolveColumn(ISemanticNode owner, string reference)
        => TryGetColumn(owner, reference, out var column) ? column : null;

    public FunctionDefinition? ResolveFunction(ISemanticNode owner, string reference)
        => TryGetFunction(owner, reference, out var function) ? function : null;

    public TypeDefinition? ResolveType(ISemanticNode owner, string reference)
        => TryGetType(owner, reference, out var type) ? type : null;

    public bool IsKnownBuiltInType(string reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return false;
        }

        var normalized = NormalizeTypeReference(reference);
        return BuiltInTypeNames.Contains(normalized);
    }

    private void Populate(DatabaseModel model)
    {
        foreach (var table in model.Tables.Values)
        {
            Register(_tables, table.Key, table);
            Register(_tables, Hkmast.Parser.SqlIdentifiers.KeyPart(table.Name), table);

            foreach (var column in table.Columns)
            {
                Register(_columns, column.Key, column);
                Register(_columns, Hkmast.Parser.SqlIdentifiers.KeyPart(column.Name), column);

                if (!string.IsNullOrWhiteSpace(column.TableName))
                {
                    Register(_columns, DatabaseModel.CreateTableQualifiedName(column.TableName, column.Name), column);
                }
            }
        }

        foreach (var function in model.Functions.Values)
        {
            Register(_functions, function.Key, function);
            Register(_functions, Hkmast.Parser.SqlIdentifiers.KeyPart(function.Name), function);
        }

        foreach (var type in model.Types.Values)
        {
            Register(_types, type.Key, type);
            Register(_types, Hkmast.Parser.SqlIdentifiers.KeyPart(type.Name), type);
        }
    }

    private static bool TryResolve<TNode>(
        ISemanticNode owner,
        string reference,
        TryGet<TNode> tryGet,
        out TNode? node)
        where TNode : class, ISemanticNode
    {
        // Stryker disable once logical : a lookup is true only for a registered node, never null, and leaves node null when it is false
        if (tryGet(reference, out node) && node is not null)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(owner.SchemaName))
        {
            var scopedReference = DatabaseModel.QualifyKey(owner.SchemaName, reference);
            // Stryker disable once logical : a lookup is true only for a registered node, never null, and leaves node null when it is false
            if (tryGet(scopedReference, out node) && node is not null)
            {
                return true;
            }
        }

        node = null;
        return false;
    }

    private static void Register<TNode>(IDictionary<string, TNode> symbols, string? key, TNode value)
        where TNode : class, ISemanticNode
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        var normalized = NormalizeKey(key);
        if (!symbols.TryGetValue(normalized, out var existing))
        {
            symbols[normalized] = value;
            return;
        }

        if (!string.Equals(existing.Key, value.Key, StringComparison.Ordinal))
        {
            symbols.Remove(normalized);
        }
    }

    private static string NormalizeKey(string key)
        => key.Trim();

    private static string NormalizeTypeReference(string reference)
    {
        var normalized = NormalizeKey(reference);
        if (normalized.EndsWith("[]", StringComparison.Ordinal))
        {
            normalized = normalized[..^2];
        }

        const string pgCatalogPrefix = "pg_catalog.";
        if (normalized.StartsWith(pgCatalogPrefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[pgCatalogPrefix.Length..];
        }

        return normalized;
    }

    private delegate bool TryGet<TNode>(string key, out TNode? node)
        where TNode : class, ISemanticNode;
}
// Step 9 — TypeResolutionPass
// Implement the TypeResolutionPass for the semantic pipeline.
// This pass performs *type resolution* — converting raw PostgreSQL type names
// into resolved TypeDefinition references. It runs AFTER DeepDependencyPass
// and BEFORE SemanticBinder.
//
// === Goals ===
// 1. Resolve raw type names into TypeDefinition references:
//      - ColumnDefinition.RawType → ColumnDefinition.ResolvedType
//      - ConstraintDefinition type references (if any)
//      - FunctionDefinition return type + argument types
//      - ViewDefinition column types (if exposed)
// 2. Use DatabaseModel type lookup rules:
//      - schema-qualified type names
//      - unqualified type names resolved by schema or fallback search
//      - built-in PostgreSQL types (int, text, bool, etc.)
// 3. Emit diagnostics for unresolved types.
// 4. Do NOT:
//      - bind semantic references (SemanticBinder)
//      - normalize expressions (ExpressionNormalizationPass)
//      - validate expressions (ValidationPass)
//      - extract dependencies (DeepDependencyPass)
// 5. TypeResolutionPass must remain type‑resolution only.
//
// === Requirements ===
// - Create a TypeResolutionPass class with:
//       DatabaseModel Execute(DatabaseModel model)
// - For each semantic definition:
//       - Resolve column types
//       - Resolve function argument and return types
//       - Resolve constraint types (if applicable)
//       - Populate ResolvedType fields
//       - Emit diagnostics for unresolved types
// - Add helper methods:
//       - ResolveType(string? schemaName, string rawTypeName)
//       - ResolveBuiltInType(string rawTypeName)
//       - AddDiagnostic(List<SemanticDiagnostic> diagnostics, string message, string source)
//
// === Type Resolution Rules ===
// - Built-in PostgreSQL types:
//       * int, integer, bigint, smallint
//       * text, varchar, char
//       * bool, boolean
//       * numeric, decimal
//       * date, timestamp, timestamptz
//       * json, jsonb
// - Schema-qualified types:
//       * "schema.type" → direct lookup
// - Unqualified types:
//       * resolve by schema first
//       * fallback to any matching type in the model
// - Array types:
//       * "type[]" → resolve base type, mark as array
// - Domain types:
//       * treat as normal types (resolved by name)
//
// === Diagnostics ===
// - Emit errors for unresolved types:
//       * columns with unknown types
//       * functions with unknown argument/return types
//       * constraints referencing unknown types
//
// === TODO for deeper type handling (later passes) ===
// - Type coercion rules (ExpressionNormalizationPass)
// - Function argument type checking (SemanticBinder)
// - CHECK expression type validation (ExpressionNormalizationPass)
// - Domain constraint validation (ValidationPass)
//
// === Copilot Guidance ===
// Generate scaffolding and initial implementations.
// Focus on type resolution only.
// Emit diagnostics for unresolved types.
// Leave TODO comments for deeper type handling.
// Begin by generating TypeResolutionPass.cs with an Execute() method and stubs for
// ResolveType(), ResolveBuiltInType(), and AddDiagnostic().

namespace Hkmast.Semantics;

internal sealed class TypeResolutionPass
{
    // Built-in type names as the parser gives them: an unquoted name is already folded to lower case, so they are matched exactly, as
    // PostgreSQL matches them. A quoted name with a capital ("Name", "Date") is never a built-in (G-275).
    private static readonly HashSet<string> SupplementalBuiltInTypeNames = new(StringComparer.Ordinal)
    {
        // Stryker disable once String : pg_query writes this spelling of a type name as its catalog name (timetz, time, timestamptz, timestamp, varbit), so a reference never has it
        "bit varying",
        "daterange",
        "int4range",
        "int8range",
        "numrange",
        // Stryker disable once String : pg_query writes this spelling of a type name as its catalog name (timetz, time, timestamptz, timestamp, varbit), so a reference never has it
        "time with time zone",
        // Stryker disable once String : pg_query writes this spelling of a type name as its catalog name (timetz, time, timestamptz, timestamp, varbit), so a reference never has it
        "time without time zone",
        // Stryker disable once String : pg_query writes this spelling of a type name as its catalog name (timetz, time, timestamptz, timestamp, varbit), so a reference never has it
        "timestamp with time zone",
        // Stryker disable once String : pg_query writes this spelling of a type name as its catalog name (timetz, time, timestamptz, timestamp, varbit), so a reference never has it
        "timestamp without time zone",
        "tsmultirange",
        // Stryker disable once String : tsquery is in the symbol table's built-in types too, so this entry only repeats it
        "tsquery",
        "tsrange",
        "tstzmultirange",
        "tstzrange",
    };

    private DatabaseModel _model = DatabaseModel.Empty;
    private SymbolTable _symbolTable = new(DatabaseModel.Empty);
    private List<SemanticDiagnostic> _diagnostics = [];
    private ISemanticNode? _currentOwner;

    // The types a table's columns name, while the table's own references are resolved: a missing one is reported for the column that names it, not
    // for the table too (G-326).
    private HashSet<string>? _columnTypes;

    public DatabaseModel Execute(DatabaseModel model)
    {
        // Stryker disable once Statement : internal pass; the pipeline always passes a model
        ArgumentNullException.ThrowIfNull(model);

        _model = model;
        _symbolTable = new SymbolTable(model);
        _diagnostics = [];

        var tables = model.Tables.Values
            .Select(ResolveTable)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var views = model.Views.Values
            .Select(ResolveView)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var functions = model.Functions.Values
            .Select(ResolveFunction)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var procedures = model.Procedures.Values
            .Select(ResolveProcedure)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var types = model.Types.Values
            .Select(ResolveTypeDefinition)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var indexes = model.Indexes.Values
            .Select(ResolveIndex)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var constraints = model.Constraints.Values
            .Select(ResolveConstraint)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var grants = model.Grants.Values
            .Select(ResolveGrant)
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);

        return model with
        {
            Tables = tables,
            Views = views,
            Functions = functions,
            Procedures = procedures,
            Types = types,
            Indexes = indexes,
            Constraints = constraints,
            Grants = grants,
            Diagnostics = model.Diagnostics.Concat(_diagnostics).ToList(),
        };
    }

    private TableDefinition ResolveTable(TableDefinition table)
    {
        var columns = table.Columns
            .Select(column => ResolveColumn(column, table.SchemaName))
            .ToArray();
        _columnTypes = columns.SelectMany(static column => column.ReferencedTypes).ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);
        ResolvedTypeSet resolvedTypes;
        try
        {
            resolvedTypes = ResolveTypeReferences(table, table.ReferencedTypes, table.SchemaName);
        }
        // Stryker disable once Block : _columnTypes is read only while a table's own references are resolved, and each table sets it before that
        finally
        {
            _columnTypes = null;
        }

        return table with
        {
            Columns = columns,
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    private ColumnDefinition ResolveColumn(ColumnDefinition column, string? ownerSchemaName)
    {
        var references = column.ReferencedTypes.ToList();
        // Stryker disable once Logical : a blank RawType added would be skipped by the loop, and one already referenced is resolved once (seenKeys)
        if (!string.IsNullOrWhiteSpace(column.RawType)
            && !references.Any(reference => string.Equals(reference, column.RawType, StringComparison.OrdinalIgnoreCase)))
        {
            references.Add(column.RawType);
        }

        // Stryker disable once NullCoalescing : a column's schema is always its table's, so either name is the same
        var resolvedTypes = ResolveTypeReferences(column, references, column.SchemaName ?? ownerSchemaName);

        // TODO: Resolve generated-expression and default-expression result types once deeper expression typing exists.
        return column with
        {
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    private ViewDefinition ResolveView(ViewDefinition view)
    {
        var resolvedTypes = ResolveTypeReferences(view, view.ReferencedTypes, view.SchemaName);

        // TODO: Resolve projected view column/result types when explicit view output metadata is modeled.
        return view with
        {
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    private FunctionDefinition ResolveFunction(FunctionDefinition function)
    {
        var resolvedTypes = ResolveTypeReferences(function, function.ReferencedTypes, function.SchemaName);

        // TODO: Resolve explicit function parameter and return signature types when FunctionDefinition exposes them directly.
        return function with
        {
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    /// <summary>
    /// Resolves a procedure's type references as a function's are (G-68). Without it a built-in type written with its short name
    /// (<c>int2</c>, <c>float8</c>, <c>bool</c>) stayed qualified with the procedure's own schema (<c>s.int2</c>), which is not a type
    /// and never matched the <c>pg_catalog</c> form the live database reports.
    /// </summary>
    private ProcedureDefinition ResolveProcedure(ProcedureDefinition procedure)
    {
        var resolvedTypes = ResolveTypeReferences(procedure, procedure.ReferencedTypes, procedure.SchemaName);

        return procedure with
        {
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    private TypeDefinition ResolveTypeDefinition(TypeDefinition type)
    {
        var resolvedTypes = ResolveTypeReferences(type, type.ReferencedTypes, type.SchemaName);
        return type with
        {
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    private IndexDefinition ResolveIndex(IndexDefinition index)
    {
        var resolvedTypes = ResolveTypeReferences(index, index.ReferencedTypes, index.SchemaName);

        // TODO: Resolve operator-class and cast-target types for index expressions when surfaced explicitly.
        return index with
        {
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    private ConstraintDefinition ResolveConstraint(ConstraintDefinition constraint)
    {
        var resolvedTypes = ResolveTypeReferences(constraint, constraint.ReferencedTypes, constraint.SchemaName);

        // TODO: Resolve CHECK-expression and domain-related type references when richer constraint typing is modeled.
        return constraint with
        {
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    private GrantDefinition ResolveGrant(GrantDefinition grant)
    {
        var resolvedTypes = ResolveTypeReferences(grant, grant.ReferencedTypes, grant.SchemaName);
        return grant with
        {
            ReferencedTypes = resolvedTypes.Keys,
            ResolvedTypes = resolvedTypes.Nodes,
        };
    }

    private ResolvedTypeSet ResolveTypeReferences(ISemanticNode owner, IEnumerable<string> rawTypeNames, string? schemaName)
    {
        var previousOwner = _currentOwner;
        _currentOwner = owner;

        try
        {
            var keys = new List<string>();
            var nodes = new List<TypeDefinition>();
            var seenKeys = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

            foreach (var rawTypeName in rawTypeNames)
            {
                if (string.IsNullOrWhiteSpace(rawTypeName))
                // Stryker disable once Block : as the statement inside it: a blank reference normalizes to a blank one, which the next check skips
                {
                    // Stryker disable once Statement : a blank reference normalizes to a blank one, which the next check skips
                    continue;
                }

                var normalizedReference = NormalizeTypeReference(rawTypeName);
                if (string.IsNullOrWhiteSpace(normalizedReference))
                // Stryker disable once Block : as the statement inside it (unreached)
                {
                    // Stryker disable once Statement : a non-blank parsed type reference always has a name before its array marks and modifiers (unreached)
                    continue;
                }

                var builtInType = ResolveBuiltInType(normalizedReference);
                if (builtInType is not null)
                {
                    if (seenKeys.Add(builtInType))
                    {
                        keys.Add(builtInType);
                    }

                    continue;
                }

                var resolvedType = ResolveType(schemaName, normalizedReference);
                if (resolvedType is not null)
                {
                    if (seenKeys.Add(resolvedType.Key))
                    {
                        keys.Add(resolvedType.Key);
                        nodes.Add(resolvedType);
                    }

                    continue;
                }

                if (seenKeys.Add(normalizedReference))
                {
                    keys.Add(normalizedReference);
                }
            }

            return new ResolvedTypeSet(keys.ToArray(), nodes.ToArray());
        }
        // Stryker disable once Block : every call sets _currentOwner before it reads it, and the calls are not nested, so restoring the previous owner changes nothing
        finally
        {
            _currentOwner = previousOwner;
        }
    }

    private TypeDefinition? ResolveType(string? schemaName, string rawTypeName)
    {
        // Stryker disable once Statement : its one caller has already skipped a blank reference
        ArgumentException.ThrowIfNullOrWhiteSpace(rawTypeName);

        var normalizedReference = NormalizeTypeReference(rawTypeName);
        if (string.IsNullOrWhiteSpace(normalizedReference))
        {
            return null;
        }

        var (qualifiedSchemaName, simpleName) = SplitQualifiedName(normalizedReference);
        if (
            // Stryker disable once Unary,Boolean,String : a qualified reference skipped here is found by the direct lookup below under the same key, and an unqualified or blank-schema one finds nothing here that the direct lookup does not
            !string.IsNullOrWhiteSpace(qualifiedSchemaName)
            && _model.TryGetType(DatabaseModel.CreateKey(qualifiedSchemaName, simpleName), out var qualifiedMatch)
            &&
            // Stryker disable once Equality : TryGetType returns true only with the type it found, and the direct lookup below would find the same one
            qualifiedMatch is not null)
        {
            return qualifiedMatch;
        }

        // Stryker disable once Logical,Equality : TryGetType returns true only with the type it found, so the null test decides nothing
        if (_model.TryGetType(normalizedReference, out var directMatch) && directMatch is not null)
        {
            return directMatch;
        }

        if (
            // Stryker disable once Unary,Boolean,String : the earlier passes qualify an unqualified reference to a project type, so one that reaches here unqualified is no type in the owner's schema (every owner has a schema)
            !string.IsNullOrWhiteSpace(schemaName)
            && _model.TryGetType(DatabaseModel.QualifyKey(schemaName, normalizedReference), out var scopedMatch)
            &&
            // Stryker disable once Equality : TryGetType returns true only with the type it found
            scopedMatch is not null)
        {
            return scopedMatch;
        }

        var fallbackMatch = _model.Types.Values.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, simpleName, StringComparison.Ordinal)
            || string.Equals(candidate.Key, normalizedReference, StringComparison.Ordinal));
        if (fallbackMatch is not null)
        {
            return fallbackMatch;
        }

        // A table or view name is also a type (its row type), so it is not a missing type (G-50); nor is a project range's multirange (G-204).
        if (IsRowType(schemaName, normalizedReference) || MultirangeTypes.FindRange(_model, schemaName, normalizedReference) is not null)
        {
            return null;
        }

        // A column reports the type it names; its table does not report it again (G-326).
        // Stryker disable once Logical : outside a table _columnTypes is null (columns are resolved before it is set, and the finally clears it), so the owner test decides nothing more
        if (_currentOwner is TableDefinition && _columnTypes?.Contains(normalizedReference) == true)
        {
            return null;
        }

        AddDiagnostic(
            _diagnostics,
            $"{_currentOwner?.Kind ?? "Node"} '{_currentOwner?.Key ?? normalizedReference}' references missing type '{normalizedReference}'.",
            nameof(TypeResolutionPass),
            SchemaScopeSeverity.ForReference(_model, string.IsNullOrWhiteSpace(qualifiedSchemaName) ? null : qualifiedSchemaName), location: SemanticPlaces.OfType(_currentOwner, normalizedReference));
        return null;
    }

    private bool IsRowType(string? schemaName, string reference)
    {
        // Stryker disable once Logical : TryGetTable and TryGetView return true only with what they found, so each null test decides nothing (this also ignores the || between them, which ATablesOrAViewsRowTypeIsAType kills)
        if ((_model.TryGetTable(reference, out var table) && table is not null)
            || (_model.TryGetView(reference, out var view) && view is not null))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(schemaName))
        // Stryker disable once Block : as the statement inside it (unreached)
        {
            // Stryker disable once Boolean : every owner whose types are resolved has a schema (unreached)
            return false;
        }

        var scopedKey = DatabaseModel.QualifyKey(schemaName, reference);
        // Stryker disable once Logical : TryGetTable and TryGetView return true only with what they found, so each null test decides nothing (this also ignores the || between them, which AnUnqualifiedRowTypeInTheOwnersSchemaIsLeftToTheSearchPathCheck kills)
        return (_model.TryGetTable(scopedKey, out table) && table is not null)
            || (_model.TryGetView(scopedKey, out view) && view is not null);
    }

    private string? ResolveBuiltInType(string rawTypeName)
    {
        // Stryker disable once Block : its one caller has already skipped a blank reference (unreached)
        if (string.IsNullOrWhiteSpace(rawTypeName))
        {
            return null;
        }

        var normalizedReference = NormalizeTypeReference(rawTypeName);
        var (_, simpleName) = SplitQualifiedName(normalizedReference);
        return _symbolTable.IsKnownBuiltInType(simpleName) || SupplementalBuiltInTypeNames.Contains(simpleName)
            ? simpleName
            : null;
    }

    private static string NormalizeTypeReference(string typeReference)
    {
        var normalized = typeReference.Trim();
        while (normalized.EndsWith("[]", StringComparison.Ordinal))
        {
            normalized = normalized[..^2].TrimEnd();
        }

        var typeModifierIndex = normalized.IndexOf('(');
        // Stryker disable once Equality : no parsed type reference starts with its modifiers, so a parenthesis is never at index 0
        if (typeModifierIndex >= 0)
        {
            normalized = normalized[..typeModifierIndex].TrimEnd();
        }

        normalized = string.Join(' ', normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

        const string pgCatalogPrefix = "pg_catalog.";
        if (normalized.StartsWith(pgCatalogPrefix, StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[pgCatalogPrefix.Length..];
        }

        return normalized;
    }

    private static (string? SchemaName, string Name) SplitQualifiedName(string typeReference)
    {
        // A schema with a dot in its name is quoted in a reference (G-376): the schema ends at the first dot outside quotes, and is compared unquoted.
        var separatorIndex = Hkmast.Parser.SqlIdentifiers.FirstSeparator(typeReference);
        if (
            // Stryker disable once Equality : no parsed type reference starts with a dot, so the separator is never at index 0
            separatorIndex <= 0
            ||
            // Stryker disable once Equality,Arithmetic : a separator at the last character would leave an empty name, and no parsed type reference ends with a dot
            separatorIndex >= typeReference.Length - 1)
        {
            return (null, typeReference);
        }

        return (
            Hkmast.Parser.SqlIdentifiers.Unquote(typeReference[..separatorIndex].Trim()),
            typeReference[(separatorIndex + 1)..].Trim());
    }

    private static void AddDiagnostic(List<SemanticDiagnostic> diagnostics, string message, string source, SemanticDiagnosticSeverity severity = SemanticDiagnosticSeverity.Error, SemanticLocation? location = null)
        => diagnostics.Add(severity == SemanticDiagnosticSeverity.Warning
            ? SemanticDiagnostics.Warning(message, location, source)
            : SemanticDiagnostics.Error(message, location, source));

    private sealed record ResolvedTypeSet(IReadOnlyList<string> Keys, IReadOnlyList<TypeDefinition> Nodes);
}

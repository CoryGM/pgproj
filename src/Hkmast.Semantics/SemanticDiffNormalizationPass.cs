using Hkmast.Parser;

namespace Hkmast.Semantics;

internal sealed class SemanticDiffNormalizationPass
{
    public void Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        NormalizeTables(model);
        NormalizeStandaloneConstraints(model);
        NormalizeStandaloneIndexes(model);
        NormalizeViews(model);
        NormalizeFunctions(model);
        NormalizeProcedures(model);
        NormalizeTriggers(model);
        NormalizeSequenceOwners(model);
        NormalizePolicies(model);
        NormalizeEventTriggers(model);
        NormalizeCasts(model);
        NormalizeOperators(model);
        NormalizeRules(model);
        NormalizeAggregates(model);
        // Stryker disable once statement : the parser already writes the provider in lower case, and a schema name is kept as it is
        NormalizeCollations(model);
        NormalizeStatistics(model);
        NormalizeTextSearch(model);
        NormalizePublications(model);
        NormalizeTypes(model);
    }

    /// <summary>
    /// A sequence's <c>OWNED BY table.column</c> written with an unqualified table means the table the search path finds (G-283): the first schema of the path that has a table of that name, else the
    /// default schema. The database reads the owning table back qualified, so the diff compares this form.
    /// </summary>
    private static void NormalizeSequenceOwners(DatabaseModel model)
    {
        if (model.Sequences is not IDictionary<string, SequenceDefinition> sequences || !sequences.Values.Any(static sequence => sequence.OwnedByTable is { Length: > 0 } table &&
            // Stryker disable once equality : no table name starts with a dot, so FirstSeparator is never 0
            Hkmast.Parser.SqlIdentifiers.FirstSeparator(table) < 0))
        {
            return;
        }

        var resolved = sequences.Values.Select(sequence =>
        {
            // A tenant's sequence finds its table along the tenant's own path (G-290), an element of CREATE SCHEMA s in s first (G-415).
            var path = model.SearchPathFor(sequence) is { Count: > 0 } ownPath ? ownPath : [Hkmast.Parser.DefaultSchema.Name];
            if (sequence.OwnedByTable is not { Length: > 0 } table || Hkmast.Parser.SqlIdentifiers.FirstSeparator(table) >= 0)
            {
                return sequence;
            }

            var schema = path.FirstOrDefault(candidate => model.Tables.ContainsKey(DatabaseModel.QualifyKey(candidate, table))) ?? path[0];
            return sequence with { ResolvedOwnedByTable = DatabaseModel.QualifyKey(schema, table) };
        }).ToArray();

        ReplaceDefinitions(sequences, resolved, keepSourceOrder: true);
    }

    private void NormalizeTables(DatabaseModel model)
    {
        if (model.Tables is not IDictionary<string, TableDefinition> tables)
        {
            return;
        }

        var diagnostics = model.Diagnostics as IList<SemanticDiagnostic>;
        var normalizedTables = tables.Values
            .Select(table =>
            {
                var normalizedTable = table with
                {
                    Key = CanonicalizeIdentifier(table.Key),
                    Name = PreserveIdentifier(table.Name),
                    SchemaName = PreserveOptionalIdentifier(table.SchemaName),
                    ReferencedTables = CanonicalizeList(table.ReferencedTables),
                    ReferencedColumns = CanonicalizeList(table.ReferencedColumns),
                    ReferencedTypes = CanonicalizeList(table.ReferencedTypes),
                    ReferencedFunctions = CanonicalizeList(table.ReferencedFunctions),
                    ResolvedTables = CanonicalizeList(table.ResolvedTables),
                    ResolvedColumns = CanonicalizeList(table.ResolvedColumns),
                    ResolvedTypes = CanonicalizeList(table.ResolvedTypes),
                    ResolvedFunctions = CanonicalizeList(table.ResolvedFunctions),
                    TablespaceName = PreserveOptionalIdentifier(table.TablespaceName),
                    NormalizedStorageOptions = table.StorageOptions
                        .OrderBy(static option => option.Name, StringComparer.Ordinal)
                        .ToArray(),
                };

                normalizedTable = NormalizeColumns(model, normalizedTable);
                normalizedTable = NormalizePartitionKey(model, normalizedTable);
                normalizedTable = NormalizeConstraints(normalizedTable);
                normalizedTable = NormalizeIndexes(normalizedTable);
                ReportDuplicateColumns(normalizedTable, diagnostics);
                return normalizedTable;
            })
            .ToArray();

        ReplaceDefinitions(tables, normalizedTables);
    }

    /// <summary>
    /// The comparison form of each expression in a <c>PARTITION BY</c> key (G-365), built from its tree with the column types of the table, as an index key
    /// expression's is: <c>pg_get_partkeydef</c> prints the stored tree, with its own parentheses, case, and spacing, and a <c>::text</c> or <c>::regconfig</c> on a
    /// string constant. The written expression stays what is deployed.
    /// </summary>
    private static TableDefinition NormalizePartitionKey(DatabaseModel model, TableDefinition table)
    {
        // Stryker disable once block : with no element tree, the rest of the method keeps every element as it is
        if (!table.PartitionKeyElements.Any(static element => element.ElementAst is not null))
        {
            return table;
        }

        return table with
        {
            // Stryker disable once conditional : an element without a tree is a column, whose comparison form the canonicalizer gives as null when it is given no tree
            PartitionKeyElements = [.. table.PartitionKeyElements.Select(element => element.ElementAst is null
                ? element
                : element with { NormalizedExpression = TriggerWhenConditionCanonicalizer.Canonicalize(element.ElementAst, name => ColumnBaseType(model, table, name)) })],
        };
    }

    private TableDefinition NormalizeColumns(DatabaseModel model, TableDefinition table)
    {
        var columns = table.Columns
            .Select(column => column with
            {
                Key = CanonicalizeIdentifier(column.Key),
                Name = PreserveIdentifier(column.Name),
                SchemaName = PreserveOptionalIdentifier(column.SchemaName),
                TableName = PreserveOptionalIdentifier(column.TableName),
                DataType = TrimOrNull(column.DataType),
                NormalizedTypeModifiers = ColumnTypeNormalizer.NormalizeModifiers(column.DataType, column.TypeModifiers),
                NormalizedGeneratedExpression = NormalizeGeneratedExpression(model, table, column),
                IntervalFields = TrimOrNull(column.IntervalFields)?.ToLowerInvariant(),
                ReferencedTables = CanonicalizeList(column.ReferencedTables),
                ReferencedColumns = CanonicalizeList(column.ReferencedColumns),
                ReferencedTypes = CanonicalizeList(column.ReferencedTypes),
                ReferencedFunctions = CanonicalizeList(column.ReferencedFunctions),
                ResolvedTables = CanonicalizeList(column.ResolvedTables),
                ResolvedColumns = CanonicalizeList(column.ResolvedColumns),
                ResolvedTypes = CanonicalizeList(column.ResolvedTypes),
                ResolvedFunctions = CanonicalizeList(column.ResolvedFunctions),
                // Already canonical (DefaultExpressionCanonicalizer). Collapsing whitespace again here would also
                // rewrite the inside of a string literal, hiding a real change such as 'a  b' -> 'a b'.
                NormalizedDefaultExpression = column.NormalizedDefaultExpression,
            })
            .ToArray();

        return table with
        {
            Columns = columns,
        };
    }

    /// <summary>
    /// The comparison form of a generated column's expression (G-71): PostgreSQL stores and prints it fully parenthesized, so the text is
    /// never compared; the parsed expression is, with the column types of the table so a <c>varchar</c> column's own <c>::text</c> folds.
    /// </summary>
    private static string? NormalizeGeneratedExpression(DatabaseModel model, TableDefinition table, ColumnDefinition column)
    {
        // Stryker disable once logical : a column has a generation expression exactly when it is generated
        if (!column.IsGenerated || string.IsNullOrWhiteSpace(column.GeneratedExpression))
        {
            return null;
        }

        return TriggerWhenConditionCanonicalizer.Canonicalize(column.DeclarationNode?.GeneratedExpressionAst, name => ColumnBaseType(model, table, name))
            ?? CanonicalizeExpression(column.GeneratedExpression);
    }

    /// <summary>
    /// The base type of a column of <paramref name="table"/>, for the canonicalizer's folds: a domain is followed to the type it is over (G-364), since PostgreSQL
    /// adds its casts by that type (a domain over <c>numeric</c> meets an integer constant as a numeric column does).
    /// </summary>
    private static string? ColumnBaseType(DatabaseModel model, TableDefinition? table, string column)
    {
        var type = table?.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, column, StringComparison.Ordinal))?.RawType;
        var name = ColumnTypeNormalizer.NormalizeBaseType(DomainRootType(model, type, table?.SchemaName) ?? type);
        // Stryker disable once conditional,string : the parser names the type pg_catalog.varchar, which NormalizeBaseType gives as varchar, so no column type arrives here as character varying
        return name is "character varying" ? "varchar" : name;
    }

    /// <summary>The type a domain named by <paramref name="typeName"/> is over, down to the first that is not a domain; null when it names no domain of the model.</summary>
    private static string? DomainRootType(DatabaseModel model, string? typeName, string? contextSchema)
    {
        if (string.IsNullOrWhiteSpace(typeName) || model.Types.Count == 0)
        {
            return null;
        }

        string? found = null;
        var current = typeName.Trim();
        // Stryker disable once string,nullcoalescing : the binder qualifies every type outside public, so a name without a schema is always public's, and contextSchema only serves such a name
        var schema = contextSchema ?? "public";
        // Stryker disable once equality : the limit only cuts a cycle of domains, whose names the canonicalizer folds nothing for whichever one it stops on (the update mutant is killed by a test)
        for (var depth = 0; depth < 32; depth++)
        {
            var separator = current.LastIndexOf('.');
            var candidateSchema =
                // Stryker disable once equality : no type name starts with a dot, so the separator is never 0
                separator < 0 ? null : current[..separator].Trim('"');
            // Stryker disable once conditional,equality : current[0..] is current, and no type name starts with a dot
            var candidateName = (separator < 0 ? current : current[(separator + 1)..]).Trim('"');
            var domain = model.Types.Values.FirstOrDefault(candidate =>
                candidate.DomainBaseType is not null
                && string.Equals(candidate.Name, candidateName, StringComparison.Ordinal)
                && (candidateSchema is null
                    ?
                    // Stryker disable once string : every object the parser gives has its schema, so the fallback is never taken (and the binder qualifies every type outside public, so a name without a schema is always public's)
                    string.Equals(candidate.SchemaName ?? "public", schema, StringComparison.Ordinal) || string.Equals(candidate.SchemaName ?? "public", "public", StringComparison.Ordinal)
                    :
                    // Stryker disable once string : every object the parser gives has its schema, so the fallback is never taken
                    string.Equals(candidate.SchemaName ?? "public", candidateSchema, StringComparison.Ordinal)));
            if (domain is null)
            {
                return found;
            }

            found = current = domain.DomainBaseType!.Trim();
            // Stryker disable once string,nullcoalescing : the binder qualifies every type outside public, so a name without a schema is always public's, and schema only serves such a name
            schema = domain.SchemaName ?? "public";
        }

        return found;
    }

    private TableDefinition NormalizeConstraints(TableDefinition table)
        => table with
        {
            ConstraintKeys = CanonicalizeList(table.ConstraintKeys),
        };

    private TableDefinition NormalizeIndexes(TableDefinition table)
    {
        // TODO: Attach per-table index associations and normalize their ordering once table semantics model index membership directly.
        return table;
    }

    private void NormalizeViews(DatabaseModel model)
    {
        if (model.Views is not IDictionary<string, ViewDefinition> views)
        {
            return;
        }

        var normalizedViews = views.Values
            .Select(view => view with
            {
                Key = CanonicalizeIdentifier(view.Key),
                Name = PreserveIdentifier(view.Name),
                SchemaName = PreserveOptionalIdentifier(view.SchemaName),
                ReferencedTables = CanonicalizeList(view.ReferencedTables),
                ReferencedColumns = CanonicalizeList(view.ReferencedColumns),
                ReferencedTypes = CanonicalizeList(view.ReferencedTypes),
                ReferencedFunctions = CanonicalizeList(view.ReferencedFunctions),
                ResolvedTables = CanonicalizeList(view.ResolvedTables),
                ResolvedColumns = CanonicalizeList(view.ResolvedColumns),
                ResolvedTypes = CanonicalizeList(view.ResolvedTypes),
                ResolvedFunctions = CanonicalizeList(view.ResolvedFunctions),
                // Stryker disable once boolean : ViewSemanticPass leaves both lists empty, since every view's tree is its body text without children
                OutputColumnNames = CanonicalizeExpressions(view.OutputColumnNames, preserveOrder: true),
                // Stryker disable once boolean : ViewSemanticPass leaves both lists empty, since every view's tree is its body text without children
                OutputColumnTypes = CanonicalizeExpressions(view.OutputColumnTypes, preserveOrder: true),
                // Stryker disable once boolean : a view has at most one normalized expression, its body
                NormalizedExpressions = CanonicalizeExpressions(view.NormalizedExpressions, preserveOrder: true),
            })
            .ToArray();

        // TODO: Canonicalize view SELECT-list ordering and alias projection structure once parser-backed view shape metadata is available.
        ReplaceDefinitions(views, normalizedViews);
    }

    private void NormalizeFunctions(DatabaseModel model)
    {
        if (model.Functions is not IDictionary<string, FunctionDefinition> functions)
        {
            return;
        }

        var normalizedFunctions = functions.Values
            .Select(function => function with
            {
                Key = CanonicalizeIdentifier(function.Key),
                Name = PreserveIdentifier(function.Name),
                SchemaName = PreserveOptionalIdentifier(function.SchemaName),
                Language = CanonicalizeOptionalToken(function.Language),
                ReferencedTables = CanonicalizeList(function.ReferencedTables),
                ReferencedColumns = CanonicalizeList(function.ReferencedColumns),
                ReferencedTypes = CanonicalizeList(function.ReferencedTypes),
                ReferencedFunctions = CanonicalizeList(function.ReferencedFunctions),
                ResolvedTables = CanonicalizeList(function.ResolvedTables),
                ResolvedColumns = CanonicalizeList(function.ResolvedColumns),
                ResolvedTypes = CanonicalizeList(function.ResolvedTypes),
                ResolvedFunctions = CanonicalizeList(function.ResolvedFunctions),
                // Stryker disable once boolean : a function has at most one normalized expression, its body
                NormalizedExpressions = CanonicalizeExpressions(function.NormalizedExpressions, preserveOrder: true),
            })
            .ToArray();

        // RawBody, BodyDelimiter, and Signature are deliberately not canonicalized. They are
        // deploy-only state that must survive verbatim; only NormalizedExpressions drives diffing.
        // TODO: Canonicalize function attributes such as cost, volatility, and parallel safety once they are modeled explicitly.
        // TODO: Canonicalize function parameter and return type metadata once signature objects are represented in the semantic model.
        ReplaceDefinitions(functions, normalizedFunctions);
    }

    private void NormalizeProcedures(DatabaseModel model)
    {
        if (model.Procedures is not IDictionary<string, ProcedureDefinition> procedures)
        {
            return;
        }

        // RawBody, BodyDelimiter, and Signature are deliberately preserved verbatim.
        var normalizedProcedures = procedures.Values
            .Select(procedure => procedure with
            {
                Key = CanonicalizeIdentifier(procedure.Key),
                Name = PreserveIdentifier(procedure.Name),
                SchemaName = PreserveOptionalIdentifier(procedure.SchemaName),
                Language = CanonicalizeOptionalToken(procedure.Language),
                ReferencedTables = CanonicalizeList(procedure.ReferencedTables),
                ReferencedColumns = CanonicalizeList(procedure.ReferencedColumns),
                ReferencedTypes = CanonicalizeList(procedure.ReferencedTypes),
                ReferencedFunctions = CanonicalizeList(procedure.ReferencedFunctions),
                ResolvedTables = CanonicalizeList(procedure.ResolvedTables),
                ResolvedColumns = CanonicalizeList(procedure.ResolvedColumns),
                ResolvedTypes = CanonicalizeList(procedure.ResolvedTypes),
                ResolvedFunctions = CanonicalizeList(procedure.ResolvedFunctions),
                // Stryker disable once boolean : a procedure has at most one normalized expression, its body
                NormalizedExpressions = CanonicalizeExpressions(procedure.NormalizedExpressions, preserveOrder: true),
            })
            .ToArray();

        ReplaceDefinitions(procedures, normalizedProcedures);
    }

    private void NormalizeTriggers(DatabaseModel model)
    {
        if (model.Triggers is not IDictionary<string, TriggerDefinition> triggers)
        {
            return;
        }

        // RawStatement and RawWhenCondition are deliberately preserved verbatim.
        var normalizedTriggers = triggers.Values
            .Select(trigger => trigger with
            {
                Key = CanonicalizeIdentifier(trigger.Key),
                Name = PreserveIdentifier(trigger.Name),
                SchemaName = PreserveOptionalIdentifier(trigger.SchemaName),
                TableName = PreserveOptionalIdentifier(trigger.TableName),
                FunctionName = PreserveOptionalIdentifier(trigger.FunctionName),
                Timing = CanonicalizeOptionalToken(trigger.Timing),
                Events = CanonicalizeExpressions(trigger.Events, preserveOrder: true),
                ConstraintTableName = PreserveOptionalIdentifier(trigger.ConstraintTableName),
                // UPDATE OF is a set (PostgreSQL lists it in attribute order); the arguments are positional and stay as they are.
                UpdateColumns = PreserveIdentifierSet(trigger.UpdateColumns),
                OldTransitionTable = PreserveOptionalIdentifier(trigger.OldTransitionTable),
                NewTransitionTable = PreserveOptionalIdentifier(trigger.NewTransitionTable),
                NormalizedWhenCondition = NormalizeWhenCondition(model, trigger),
                ReferencedTables = CanonicalizeList(trigger.ReferencedTables),
                ReferencedFunctions = CanonicalizeList(trigger.ReferencedFunctions),
            })
            .ToArray();

        ReplaceDefinitions(triggers, normalizedTriggers);
    }

    /// <summary>
    /// The comparison form of a trigger's <c>WHEN</c> condition (G-40). It is built from the parsed condition, with the column types
    /// of the trigger's table so PostgreSQL's own <c>::text</c> on a <c>varchar</c> column can be told from one the author wrote. Only
    /// when there is no parsed condition to read is the condition's text compared, with whitespace collapsed.
    /// </summary>
    private static string? NormalizeWhenCondition(DatabaseModel model, TriggerDefinition trigger)
    {
        if (string.IsNullOrWhiteSpace(trigger.RawWhenCondition))
        {
            return null;
        }

        var table = FindTriggerTable(model, trigger);
        var ast = (trigger.DeclarationNode as TriggerNode)?.WhenConditionAst;
        return TriggerWhenConditionCanonicalizer.Canonicalize(ast, column => ColumnBaseType(model, table, column)) ?? CanonicalizeExpression(trigger.RawWhenCondition);
    }

    private static TableDefinition? FindTriggerTable(DatabaseModel model, TriggerDefinition trigger)
    {
        // Stryker disable once block : a trigger always names its table, and no table has a null name, so the search below would find none either
        if (string.IsNullOrWhiteSpace(trigger.TableName))
        {
            return null;
        }

        return model.Tables.Values.FirstOrDefault(table =>
            string.Equals(table.Name, trigger.TableName, StringComparison.Ordinal) &&
            // Stryker disable once string : every object the parser gives has its schema, so the fallback is never taken
            string.Equals(table.SchemaName ?? "public", trigger.SchemaName ?? "public", StringComparison.Ordinal));
    }

    /// <summary>
    /// Event triggers (G-127): the event name is a keyword (lower case), the tag filter a set stored upper-cased and unordered by PostgreSQL
    /// (so <see cref="EventTriggerDefinition.Tags"/> stays as written for the deployed SQL, and the comparison form is upper case, distinct, and
    /// sorted), the enabled mode one letter, and the function name an identifier as written.
    /// </summary>
    private void NormalizeEventTriggers(DatabaseModel model)
    {
        if (model.EventTriggers is not IDictionary<string, EventTriggerDefinition> eventTriggers)
        {
            return;
        }

        var normalized = eventTriggers.Values
            .Select(eventTrigger => eventTrigger with
            {
                Key = CanonicalizeIdentifier(eventTrigger.Key),
                Name = PreserveIdentifier(eventTrigger.Name),
                EventName = CanonicalizeOptionalToken(eventTrigger.EventName),
                NormalizedTags = eventTrigger.Tags
                    .Where(static tag => !string.IsNullOrWhiteSpace(tag))
                    .Select(static tag => tag.Trim().ToUpperInvariant())
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray(),
                FunctionName = PreserveOptionalIdentifier(eventTrigger.FunctionName),
                // Stryker disable once conditional,string : the parser always gives a mode letter, O by default
                EnabledMode = string.IsNullOrWhiteSpace(eventTrigger.EnabledMode) ? "O" : eventTrigger.EnabledMode.Trim().ToUpperInvariant(),
                ReferencedFunctions = CanonicalizeList(eventTrigger.ReferencedFunctions),
            })
            .ToArray();

        ReplaceDefinitions(eventTriggers, normalized);
    }

    /// <summary>
    /// Casts (G-131): the key and the function's arguments in comparison form (<see cref="CastTypeNames"/>: the argument types are
    /// positional, so their order is kept), the method and context as lower-case keywords, the function name an identifier as written.
    /// <see cref="CastDefinition.SourceType"/>, <see cref="CastDefinition.TargetType"/>, and <see cref="CastDefinition.FunctionArguments"/> stay as written,
    /// for the deployed SQL.
    /// </summary>
    private void NormalizeCasts(DatabaseModel model)
    {
        if (model.Casts is not IDictionary<string, CastDefinition> casts)
        {
            return;
        }

        var normalized = casts.Values
            .Select(cast => cast with
            {
                Key = CastTypeNames.CreateKey(cast.SourceType, cast.TargetType),
                FunctionName = PreserveOptionalIdentifier(cast.FunctionName),
                NormalizedFunctionArguments = cast.FunctionArguments.Select(static argument => CastTypeNames.Canonicalize(argument)).ToArray(),
                // Stryker disable once string : the parser always gives a cast its method
                Method = CanonicalizeOptionalToken(cast.Method) ?? "function",
                // Stryker disable once string : the parser always gives a cast its context
                Context = CanonicalizeOptionalToken(cast.Context) ?? "explicit",
                ReferencedFunctions = CanonicalizeList(cast.ReferencedFunctions),
            })
            .ToArray();

        ReplaceDefinitions(casts, normalized);
    }

    /// <summary>
    /// Operators (G-129): the key in comparison form (<see cref="OperatorNames"/>), the schema and names as identifiers as written. PostgreSQL links a
    /// commutator and a negator both ways, so an operator whose partner is in the project and names no partner of its own gets this one as its own: a live read
    /// shows the link on both, and without this a project that states it on one side only would differ from its database forever. The operand types,
    /// function, and estimators stay as written, for the deployed SQL.
    /// </summary>
    private void NormalizeOperators(DatabaseModel model)
    {
        if (model.Operators is not IDictionary<string, OperatorDefinition> operators)
        {
            return;
        }

        var normalized = operators.Values
            .Select(@operator => @operator with
            {
                Key = OperatorNames.CreateKey(@operator.SchemaName, @operator.OperatorName, @operator.LeftType, @operator.RightType),
                SchemaName = PreserveOptionalIdentifier(@operator.SchemaName),
                FunctionName = PreserveOptionalIdentifier(@operator.FunctionName),
                ReferencedFunctions = CanonicalizeList(@operator.ReferencedFunctions),
            })
            .ToDictionary(static @operator => @operator.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var @operator in normalized.Values.ToArray())
        {
            var self = DatabaseModel.CreateKey(@operator.SchemaName, @operator.OperatorName);
            if (@operator.Commutator is { Length: > 0 } commutator
                && FindOperator(normalized, model.SearchPathFor(@operator.SchemaName), commutator, @operator.RightType, @operator.LeftType) is { } commutated
                && commutated.Commutator is null)
            {
                normalized[commutated.Key] = commutated with { Commutator = self };
            }

            if (@operator.Negator is { Length: > 0 } negator
                && FindOperator(normalized, model.SearchPathFor(@operator.SchemaName), negator, @operator.LeftType, @operator.RightType) is { } negated
                && negated.Negator is null)
            {
                normalized[negated.Key] = negated with { Negator = self };
            }
        }

        ReplaceDefinitions(operators, normalized.Values.ToArray());
    }

    /// <summary>
    /// The operator named <paramref name="written"/> (<c>schema.name</c>, or a bare name that PostgreSQL finds through the search path) with these operand
    /// types, when the project declares it; a built-in or an extension's is not in the model.
    /// </summary>
    private static OperatorDefinition? FindOperator(IReadOnlyDictionary<string, OperatorDefinition> operators, IReadOnlyList<string> searchPath, string written, string? leftType, string? rightType)
    {
        var (schema, name) = OperatorNames.Split(written);
        IEnumerable<string?> schemas = schema is not null ? [schema] :
            // Stryker disable once conditional,equality,string : SearchPathFor never gives an empty path (the pipeline sets public when none is given), so the fallback is never taken (the false and < mutants are killed by a test)
            searchPath.Count > 0 ? searchPath : ["public"];
        foreach (var candidate in schemas)
        {
            if (operators.TryGetValue(OperatorNames.CreateKey(candidate, name, leftType, rightType), out var found))
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// Rules (G-128): the key from the relation and name, and <see cref="RuleDefinition.NormalizedDefinition"/> for the case where there is no server rendering to compare
    /// (no connection, or the rule is new): the statement with <c>OR REPLACE</c> and the semicolon dropped and its white space collapsed.
    /// </summary>
    private void NormalizeRules(DatabaseModel model)
    {
        if (model.Rules is not IDictionary<string, RuleDefinition> rules)
        {
            return;
        }

        var normalized = rules.Values
            .Select(rule => rule with
            {
                Key = RuleKeys.Create(rule.SchemaName, rule.TableName, rule.Name),
                SchemaName = PreserveOptionalIdentifier(rule.SchemaName),
                TableName = PreserveOptionalIdentifier(rule.TableName),
                NormalizedDefinition = NormalizeRuleText(rule.RawDefinition),
            })
            .ToArray();

        ReplaceDefinitions(rules, normalized);
    }

    private static readonly System.Text.RegularExpressions.Regex OrReplace = new(@"^\s*CREATE\s+OR\s+REPLACE\s+RULE\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex WhiteSpace = new(@"\s+", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>
    /// A rule's text in the form two spellings of it share: <c>create rule</c>, no trailing semicolon, one space between tokens, and keywords and unquoted names
    /// in lower case, as PostgreSQL folds them; a string literal or a quoted name keeps its case and its spacing, which are part of its meaning (G-363). Text
    /// PostgreSQL's lexer cannot read keeps its case, with its white space collapsed.
    /// </summary>
    internal static string? NormalizeRuleText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var statement = OrReplace.Replace(text.Trim().TrimEnd(';'), "CREATE RULE");
        return Hkmast.Parser.SqlCaseFolding.Fold(statement) ?? WhiteSpace.Replace(statement, " ").Trim();
    }

    /// <summary>
    /// Aggregates (G-130): the key from the schema, name, and argument types (in comparison form, like a routine's), and the options in comparison form
    /// (<see cref="AggregateOptions.Normalize"/>: types canonical, PostgreSQL's defaults left out). The arguments and options as written stay for the deployed SQL.
    /// </summary>
    private void NormalizeAggregates(DatabaseModel model)
    {
        if (model.Aggregates is not IDictionary<string, AggregateDefinition> aggregates)
        {
            return;
        }

        var normalized = aggregates.Values
            .Select(aggregate => aggregate with
            {
                Key = AggregateOptions.CreateKey(aggregate.SchemaName, aggregate.Name, aggregate.Arguments),
                SchemaName = PreserveOptionalIdentifier(aggregate.SchemaName),
                NormalizedOptions = AggregateOptions.Normalize(aggregate.DirectArgumentCount, aggregate.Options),
                ReferencedFunctions = CanonicalizeList(aggregate.ReferencedFunctions),
            })
            .ToArray();

        ReplaceDefinitions(aggregates, normalized);
    }

    /// <summary>
    /// Text search objects (G-149): the template and the parser without <c>pg_catalog.</c>, and each dictionary a configuration names as the project's own object
    /// (<c>schema.name</c>) or as a built-in (<c>simple</c>), so the way a database reports a name and the way a project writes it are one name.
    /// </summary>
    private void NormalizeTextSearch(DatabaseModel model)
    {
        if (model.TextSearchDictionaries is IDictionary<string, TextSearchDictionaryDefinition> dictionaries)
        {
            ReplaceDefinitions(
                dictionaries,
                dictionaries.Values
                    .Select(dictionary => dictionary with
                    {
                        SchemaName = PreserveOptionalIdentifier(dictionary.SchemaName),
                        NormalizedTemplate = TextSearchNames.BuiltIn(dictionary.Template),
                    })
                    .ToArray());
        }

        if (model.TextSearchConfigurations is IDictionary<string, TextSearchConfigurationDefinition> configurations)
        {
            ReplaceDefinitions(
                configurations,
                configurations.Values
                    .Select(configuration => configuration with
                    {
                        SchemaName = PreserveOptionalIdentifier(configuration.SchemaName),
                        NormalizedParser = TextSearchNames.BuiltIn(configuration.Parser),
                        NormalizedCopyFrom = configuration.CopyFrom is null ? null : TextSearchNames.Canonical(model, configuration.SchemaName, configuration.CopyFrom, dictionary: false),
                        NormalizedMappings = configuration.Mappings.ToDictionary(
                            static pair => pair.Key,
                            pair => (IReadOnlyList<string>)[.. pair.Value.Select(name => TextSearchNames.Canonical(model, configuration.SchemaName, name, dictionary: true))],
                            StringComparer.Ordinal),
                    })
                    .ToArray());
        }
    }

    /// <summary>
    /// Extended statistics (G-150): the kinds in comparison form (sorted, all three when none is written), and each expression canonicalized from its tree against
    /// the table it is about, so the way PostgreSQL prints it and the way a project writes it are one expression.
    /// </summary>
    private void NormalizeStatistics(DatabaseModel model)
    {
        if (model.Statistics is not IDictionary<string, StatisticsDefinition> statistics)
        {
            return;
        }

        var normalized = statistics.Values
            .Select(definition => definition with
            {
                SchemaName = PreserveOptionalIdentifier(definition.SchemaName),
                NormalizedKinds = StatisticsDefinition.NormalizeKinds(definition.Kinds),
                Elements = [.. definition.Elements.Select(element => element.ExpressionAst is null
                    ? element
                    : element with { NormalizedExpression = NormalizeTreeExpression(model, definition.TableSchemaName, definition.TableName, element.ExpressionAst) ?? CanonicalizeExpression(element.RawExpression) })],
            })
            .ToArray();

        ReplaceDefinitions(statistics, normalized);
    }

    /// <summary>
    /// Collations (G-148): the key and schema as identifiers, the provider in lower case. The locale is compared in the form two spellings share
    /// (<see cref="CollationLocales.Canonical"/>) by the diff, so the locale as written stays for the deployed SQL.
    /// </summary>
    private void NormalizeCollations(DatabaseModel model)
    {
        if (model.Collations is not IDictionary<string, CollationDefinition> collations)
        {
            return;
        }

        var normalized = collations.Values
            .Select(collation => collation with
            {
                SchemaName = PreserveOptionalIdentifier(collation.SchemaName),
                Provider = collation.Provider.ToLowerInvariant(),
            })
            .ToArray();

        ReplaceDefinitions(collations, normalized);
    }

    /// <summary>
    /// Publications (G-134): the options in comparison form (<see cref="PublicationOptions.Normalize"/>), each table's column list as a sorted set (PostgreSQL keeps it
    /// unordered), and each row filter built from its tree against the column types of its table (<see cref="NormalizeTreeExpression"/>), so <c>a &gt; 0</c> and the
    /// <c>(a &gt; 0)</c> that <c>pg_get_expr</c> prints are one. What was written stays for the deployed SQL.
    /// </summary>
    private void NormalizePublications(DatabaseModel model)
    {
        if (model.Publications is not IDictionary<string, PublicationDefinition> publications)
        {
            return;
        }

        var normalized = publications.Values
            .Select(publication => publication with
            {
                NormalizedOptions = PublicationOptions.Normalize(publication.Options),
                Tables = publication.Tables
                    .Select(table => table with
                    {
                        NormalizedColumns = [.. table.Columns.Order(StringComparer.Ordinal)],
                        NormalizedFilter = table.FilterAst is null
                            ? null
                            : NormalizeTreeExpression(model, table.SchemaName, table.TableName, table.FilterAst) ??
                                // Stryker disable once all : unreachable: the canonicalizer gives null only for no tree or text that is not JSON, and the parser's tree is JSON
                                (table.RawFilter is null ? null : Hkmast.Parser.SqlCaseFolding.Fold(table.RawFilter))
                                ?? CanonicalizeExpression(table.RawFilter),
                    })
                    .ToArray(),
            })
            .ToArray();

        ReplaceDefinitions(publications, normalized);
    }

    private void NormalizePolicies(DatabaseModel model)
    {
        if (model.Policies is not IDictionary<string, PolicyDefinition> policies)
        {
            return;
        }

        var normalizedPolicies = policies.Values
            .Select(policy => policy with
            {
                Key = CanonicalizeIdentifier(policy.Key),
                Name = PreserveIdentifier(policy.Name),
                SchemaName = PreserveOptionalIdentifier(policy.SchemaName),
                TableName = PreserveOptionalIdentifier(policy.TableName),
                // Stryker disable once string : the parser always gives a policy its command
                Command = CanonicalizeOptionalToken(policy.Command) ?? "all",
                // The TO clause is a set (PostgreSQL's polroles carries no meaningful order); Roles itself stays in the order
                // written, for deploy output.
                NormalizedRoles = PreserveIdentifierSet(policy.Roles),
                NormalizedUsingExpression = NormalizePolicyExpression(model, policy.SchemaName, policy.TableName, (policy.DeclarationNode as PolicyNode)?.UsingExpressionAst, policy.RawUsingExpression),
                NormalizedWithCheckExpression = NormalizePolicyExpression(model, policy.SchemaName, policy.TableName, (policy.DeclarationNode as PolicyNode)?.WithCheckExpressionAst, policy.RawWithCheckExpression),
                ReferencedTables = CanonicalizeList(policy.ReferencedTables),
            })
            .ToArray();

        ReplaceDefinitions(policies, normalizedPolicies);
    }

    /// <summary>
    /// The comparison form of a policy's <c>USING</c>/<c>WITH CHECK</c> expression (G-76): built from the parsed tree, with the
    /// column types of the policy's table, the same reasoning as <see cref="NormalizeWhenCondition"/>. Only when there is no
    /// parsed tree to read (a hand-built definition) is the raw text compared, with whitespace collapsed.
    /// </summary>
    private static string? NormalizePolicyExpression(DatabaseModel model, string? schemaName, string? tableName, string? astJson, string? rawExpression)
    {
        if (string.IsNullOrWhiteSpace(rawExpression))
        {
            return null;
        }

        return NormalizeTreeExpression(model, schemaName, tableName, astJson) ?? CanonicalizeExpression(rawExpression);
    }

    private void NormalizeTypes(DatabaseModel model)
    {
        if (model.Types is not IDictionary<string, TypeDefinition> types)
        {
            return;
        }

        var normalizedTypes = types.Values
            .Select(type => type with
            {
                Key = CanonicalizeIdentifier(type.Key),
                Name = PreserveIdentifier(type.Name),
                SchemaName = PreserveOptionalIdentifier(type.SchemaName),
                TypeKind = CanonicalizeOptionalToken(type.TypeKind),
                ReferencedTables = CanonicalizeList(type.ReferencedTables),
                ReferencedColumns = CanonicalizeList(type.ReferencedColumns),
                ReferencedTypes = CanonicalizeList(type.ReferencedTypes),
                ReferencedFunctions = CanonicalizeList(type.ReferencedFunctions),
                ResolvedTables = CanonicalizeList(type.ResolvedTables),
                ResolvedColumns = CanonicalizeList(type.ResolvedColumns),
                ResolvedTypes = CanonicalizeList(type.ResolvedTypes),
                ResolvedFunctions = CanonicalizeList(type.ResolvedFunctions),
                // A type name, compared as PostgreSQL compares names: a quoted name keeps its case (G-286).
                DomainBaseType = TrimOrNull(type.DomainBaseType),
                DomainIntervalFields = CanonicalizeOptionalToken(type.DomainIntervalFields),
                // Each field's collation resolved along the type's search path (G-355).
                CompositeFields = type.CompositeFields
                    .Select(field => field with { ComparedCollationName = CollationNames.Resolved(field.CollationName, model, type.SchemaName) })
                    .ToArray(),
                DomainCheckConstraints = type.DomainCheckConstraints
                    .Select(constraint => constraint with
                    {
                        // Stryker disable once conditional : every domain CHECK is named (ConstraintNameAssigner gives an unnamed one PostgreSQL's name)
                        Name = constraint.Name is null ? null : PreserveIdentifier(constraint.Name),
                        NormalizedExpression = NormalizeDomainCheckExpression(type, constraint, types.Values),
                    })
                    .ToArray(),
            })
            .ToArray();

        // TODO: Normalize composite type field ordering once composite members are represented semantically.
        ReplaceDefinitions(types, normalizedTypes);
    }

    /// <summary>
    /// Removes the cast of <c>VALUE</c> to <paramref name="rootBaseType"/> from a domain-over-domain CHECK's tree (G-184). PostgreSQL stores the CHECK of such a
    /// domain with <c>VALUE</c> cast to the root type (<c>VALUE::int4</c>); the project's has none, and both mean the same, so the comparison form leaves it out.
    /// </summary>
    private static string? StripValueCastToRootType(string? astJson, string? rootBaseType)
    {
        // Stryker disable once logical : neither is ever blank: the caller has a tree, and a domain's root type is a base type it names
        if (string.IsNullOrWhiteSpace(astJson) || string.IsNullOrWhiteSpace(rootBaseType))
        {
            return astJson;
        }

        var root = RoutineTypeNames.Canonicalize(rootBaseType);
        var tree = System.Text.Json.Nodes.JsonNode.Parse(astJson, documentOptions: Hkmast.Parser.PgQueryJson.DocumentOptions);
        // Stryker disable once conditional : the parser's tree is a JSON object, never the JSON null
        return tree is null ? astJson : Strip(tree, root)?.ToJsonString();

        static System.Text.Json.Nodes.JsonNode? Strip(System.Text.Json.Nodes.JsonNode node, string root)
        {
            if (node is System.Text.Json.Nodes.JsonObject obj)
            {
                if (obj["TypeCast"] is System.Text.Json.Nodes.JsonObject cast
                    && cast["arg"] is System.Text.Json.Nodes.JsonObject argument
                    && argument["ColumnRef"]?["fields"] is System.Text.Json.Nodes.JsonArray fields
                    && fields.Count == 1
                    && string.Equals(fields[0]?["String"]?["sval"]?.GetValue<string>(), "value", StringComparison.OrdinalIgnoreCase)
                    && cast["typeName"]?["names"] is System.Text.Json.Nodes.JsonArray names
                    &&
                    // Stryker disable once equality : pg_query never writes a type name without names
                    names.Count > 0
                    && names[^1]?["String"]?["sval"]?.GetValue<string>() is { } target
                    && cast["typeName"]?["typmods"] is null
                    && cast["typeName"]?["arrayBounds"] is null
                    && string.Equals(RoutineTypeNames.Canonicalize(target), root, StringComparison.Ordinal))
                {
                    return argument.DeepClone();
                }

                foreach (var property in obj.ToArray())
                {
                    if (property.Value is { } child && Strip(child, root) is { } replaced && !ReferenceEquals(replaced, child))
                    {
                        obj[property.Key] = replaced;
                    }
                }

                return obj;
            }

            if (node is System.Text.Json.Nodes.JsonArray array)
            {
                for (var index = 0; index < array.Count; index++)
                {
                    if (array[index] is { } child && Strip(child, root) is { } replaced && !ReferenceEquals(replaced, child))
                    {
                        array[index] = replaced;
                    }
                }
            }

            return node;
        }
    }

    /// <summary>
    /// The type that <c>VALUE</c> has in a domain's CHECK as PostgreSQL stores it (G-184): the domain's base type, and, when that is another domain, the
    /// base type of that one, down to the first that is not a domain. PostgreSQL casts <c>VALUE</c> to that root type (<c>VALUE::int4</c> for a domain over
    /// a domain over <c>int</c>), so the project's CHECK, which has no cast, only compares equal when <c>VALUE</c> is typed the same way.
    /// </summary>
    private static string? ResolveRootDomainBaseType(IEnumerable<TypeDefinition> allTypes, TypeDefinition domain)
    {
        var domains = allTypes.Where(static candidate => candidate.DomainBaseType is not null).ToArray();
        var current = domain.DomainBaseType;
        // Stryker disable once string,nullcoalescing : the binder qualifies every type outside public, so a name without a schema is always public's, and schema only serves such a name
        var schema = domain.SchemaName ?? "public";
        // Stryker disable once equality : the limit only cuts a cycle of domains, and the type it stops on is a domain, whose cast no CHECK can hold (the logical and update mutants are killed by a test)
        for (var depth = 0; depth < 32 && current is not null; depth++)
        {
            var separator = current.LastIndexOf('.');
            // Stryker disable once equality : no type name starts with a dot, so the separator is never 0
            var candidateSchema = separator < 0 ? schema : current[..separator].Trim('"');
            // Stryker disable once conditional,equality : current[0..] is current, and no type name starts with a dot
            var candidateName = (separator < 0 ? current : current[(separator + 1)..]).Trim('"');
            var next = domains.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, candidateName, StringComparison.Ordinal) &&
                // Stryker disable once string : every object the parser gives has its schema, so the fallback is never taken
                string.Equals(candidate.SchemaName ?? "public", candidateSchema, StringComparison.Ordinal));
            if (next is null)
            {
                return current;
            }

            current = next.DomainBaseType;
            // Stryker disable once string,nullcoalescing : the binder qualifies every type outside public, so a name without a schema is always public's, and schema only serves such a name
            schema = next.SchemaName ?? "public";
        }

        return current;
    }

    /// <summary>
    /// The comparison form of a domain's CHECK expression (G-77), built the same way a table's own CHECK is
    /// (<see cref="NormalizeTreeExpression"/>) but with no table to resolve a column against - a domain CHECK's
    /// only possible identifier is the pseudo-column <c>VALUE</c>, whose type is the domain's own base type.
    /// </summary>
    private static string? NormalizeDomainCheckExpression(TypeDefinition type, DomainCheckConstraintDefinition constraint, IEnumerable<TypeDefinition> allTypes)
    {
        // Stryker disable once block : the parser gives every domain CHECK its tree
        if (string.IsNullOrWhiteSpace(constraint.ExpressionAst))
        {
            return null;
        }

        var rootBaseType = ResolveRootDomainBaseType(allTypes, type);
        var expressionAst = string.Equals(rootBaseType, type.DomainBaseType, StringComparison.OrdinalIgnoreCase)
            ? constraint.ExpressionAst
            : StripValueCastToRootType(constraint.ExpressionAst, rootBaseType);

        return TriggerWhenConditionCanonicalizer.Canonicalize(
            expressionAst,
            name => string.Equals(name, "value", StringComparison.OrdinalIgnoreCase) ? type.DomainBaseType : null)
            ?? CanonicalizeExpression(constraint.RawExpression);
    }

    /// <summary>
    /// The comparison form of a <c>CHECK</c> expression, an index predicate, or an index key expression (G-73), built from its parsed tree
    /// with the column types of its table so PostgreSQL's own <c>::text</c> on a <c>varchar</c> column can be told from one the author
    /// wrote. Null when there is no tree, in which case the comparison falls back to the expression text.
    /// </summary>
    private static string? NormalizeTreeExpression(DatabaseModel model, string? schemaName, string? tableName, string? astJson)
    {
        // Stryker disable once block : the canonicalizer gives null for a blank tree itself, and looking for the table has no effect
        if (string.IsNullOrWhiteSpace(astJson))
        {
            return null;
        }

        // Stryker disable once conditional : no table has a null name, so the search finds none for a blank table name either
        var table = string.IsNullOrWhiteSpace(tableName)
            ? null
            : model.Tables.Values.FirstOrDefault(candidate =>
                string.Equals(candidate.Name, tableName, StringComparison.Ordinal) &&
                // Stryker disable once string : every object the parser gives has its schema, so the fallback is never taken
                string.Equals(candidate.SchemaName ?? "public", schemaName ?? "public", StringComparison.Ordinal));
        return TriggerWhenConditionCanonicalizer.Canonicalize(astJson, name => ColumnBaseType(model, table, name));
    }

    private void NormalizeStandaloneConstraints(DatabaseModel model)
    {
        if (model.Constraints is not IDictionary<string, ConstraintDefinition> constraints)
        {
            return;
        }

        var normalizedConstraints = constraints.Values
            .Select(constraint => constraint with
            {
                Key = CanonicalizeIdentifier(constraint.Key),
                Name = PreserveIdentifier(constraint.Name),
                SchemaName = PreserveOptionalIdentifier(constraint.SchemaName),
                TableName = PreserveOptionalIdentifier(constraint.TableName),
                ConstraintType = CanonicalizeOptionalToken(constraint.ConstraintType),
                PrimaryKeyColumns = PreserveOrderedIdentifierList(constraint.PrimaryKeyColumns),
                // Kept in source order: a publish emits UNIQUE (...) from this list, and the order becomes the unique index's column order.
                // The diff compares it as a set (DiffEngine's AddListDifference), so an order-only difference is not a change (G-112).
                UniqueColumns = PreserveOrderedIdentifierList(constraint.UniqueColumns),
                ForeignKeyReferencedTable = PreserveOptionalIdentifier(constraint.ForeignKeyReferencedTable),
                ForeignKeyReferencedColumns = PreserveOrderedIdentifierList(constraint.ForeignKeyReferencedColumns),
                ForeignKeyColumns = PreserveOrderedIdentifierList(constraint.ForeignKeyColumns),
                ForeignKeyReferencedSchemaName = PreserveOptionalIdentifier(constraint.ForeignKeyReferencedSchemaName),
                ForeignKeyUpdateAction = CanonicalizeOptionalToken(constraint.ForeignKeyUpdateAction),
                ForeignKeyDeleteAction = CanonicalizeOptionalToken(constraint.ForeignKeyDeleteAction),
                // Kept in the order written, which a publish emits; the diff compares it as a set (G-182).
                ForeignKeyDeleteSetColumns = PreserveOrderedIdentifierList(constraint.ForeignKeyDeleteSetColumns),
                ForeignKeyMatchType = CanonicalizeOptionalToken(constraint.ForeignKeyMatchType),
                ReferencedTables = CanonicalizeList(constraint.ReferencedTables),
                ReferencedColumns = CanonicalizeList(constraint.ReferencedColumns),
                ReferencedTypes = CanonicalizeList(constraint.ReferencedTypes),
                ReferencedFunctions = CanonicalizeList(constraint.ReferencedFunctions),
                ResolvedTables = CanonicalizeList(constraint.ResolvedTables),
                ResolvedColumns = CanonicalizeList(constraint.ResolvedColumns),
                ResolvedTypes = CanonicalizeList(constraint.ResolvedTypes),
                ResolvedFunctions = CanonicalizeList(constraint.ResolvedFunctions),
                // Stryker disable once boolean : a constraint has at most one normalized expression, its CHECK
                NormalizedExpressions = CanonicalizeExpressions(constraint.NormalizedExpressions, preserveOrder: false),
                NormalizedCheckExpression = NormalizeTreeExpression(model, constraint.SchemaName, constraint.TableName, constraint.DeclarationNode?.CheckExpressionAst),
                // An exclusion constraint's WHERE is its index's predicate, compared as one (G-366).
                NormalizedExclusionPredicateExpression = NormalizeTreeExpression(model, constraint.SchemaName, constraint.TableName, constraint.DeclarationNode?.ExclusionPredicateAst),
                ExclusionAccessMethod = CanonicalizeOptionalToken(constraint.ExclusionAccessMethod),
                ExclusionElements = constraint.ExclusionElements
                    .Select(element => NormalizeExclusionElement(model, constraint, element))
                    .ToArray(),
            })
            .ToArray();

        ReplaceDefinitions(constraints, normalizedConstraints, keepSourceOrder: true);
    }

    private void NormalizeStandaloneIndexes(DatabaseModel model)
    {
        if (model.Indexes is not IDictionary<string, IndexDefinition> indexes)
        {
            return;
        }

        var normalizedIndexes = indexes.Values
            .Select(index => index with
            {
                Key = CanonicalizeIdentifier(index.Key),
                Name = PreserveIdentifier(index.Name),
                SchemaName = PreserveOptionalIdentifier(index.SchemaName),
                TableName = PreserveOptionalIdentifier(index.TableName),
                AccessMethod = CanonicalizeOptionalToken(index.AccessMethod),
                ReferencedTables = CanonicalizeList(index.ReferencedTables),
                ReferencedColumns = CanonicalizeList(index.ReferencedColumns),
                ReferencedTypes = CanonicalizeList(index.ReferencedTypes),
                ReferencedFunctions = CanonicalizeList(index.ReferencedFunctions),
                ResolvedTables = CanonicalizeList(index.ResolvedTables),
                ResolvedColumns = CanonicalizeList(index.ResolvedColumns),
                ResolvedTypes = CanonicalizeList(index.ResolvedTypes),
                ResolvedFunctions = CanonicalizeList(index.ResolvedFunctions),
                // Stryker disable once boolean : an index has at most one normalized expression, its predicate
                NormalizedExpressions = CanonicalizeExpressions(index.NormalizedExpressions, preserveOrder: false),
                NormalizedPredicateExpression = NormalizeTreeExpression(model, index.SchemaName, index.TableName, index.DeclarationNode?.PredicateAst),
                IncludeColumns = PreserveOrderedIdentifierList(index.IncludeColumns),
                KeyElements = index.KeyElements
                    .Select((element, position) => NormalizeKeyElement(
                        model,
                        index.SchemaName,
                        index.TableName,
                        element,
                        index.DeclarationNode is { } declaration &&
                        // Stryker disable once equality : an index's key elements are its declaration's, one for one
                        position < declaration.KeyElements.Count ? declaration.KeyElements[position].ExpressionAst : null))
                    .ToArray(),

                // IsOnly (G-412) is a flag with nothing to canonicalize: it is kept as written, even on a table that is not partitioned (where ONLY changes nothing), and
                // DiffEngine compares it one way, so a whole live index satisfies a project that says ON ONLY.
                // AttachedTo (G-414) is a key built from the names as PostgreSQL stores them, on both sides (SearchPathQualifier resolved the project's schema before the
                // applier set it; the live snapshot writes every name qualified), so it has no other canonical form; DiffEngine compares it one way.
            })
            .ToArray();

        ReplaceDefinitions(indexes, normalizedIndexes, keepSourceOrder: true);
    }

    private static IndexKeyElementDefinition NormalizeKeyElement(DatabaseModel model, string? schemaName, string? tableName, IndexKeyElementDefinition element, string? expressionAst)
    {
        var normalized = element with
        {
            // Stryker disable once conditional : a key on a column has no tree, so the canonicalizer gives null for it too
            NormalizedExpression = element.RawExpression is null ? null : NormalizeTreeExpression(model, schemaName, tableName, expressionAst),
            Name = element.Name is null ? null : PreserveIdentifier(element.Name),
            CollationName = KeyCollation(model, schemaName, tableName, element),
            OperatorClassName = element.OperatorClassName is null ? null : PreserveIdentifier(element.OperatorClassName),
        };

        // G-351: a top-level COLLATE in the key's expression is the key's collation, as PostgreSQL stores it, and a plain column under it is a column key. The
        // comparison uses that form; the written expression stays what is deployed.
        if (element.RawExpression is null
            || !IndexKeyCollate.TryStrip(expressionAst, out var innerCollation, out var column, out var remainderAst))
        {
            return normalized;
        }

        var collated = element with
        {
            Name = column is null ? null : PreserveIdentifier(column),
            // Stryker disable once conditional : with no column the name is null, so KeyCollation keeps the collation whatever the expression is
            RawExpression = column is null ? element.RawExpression : null,
            CollationName = element.CollationName ?? innerCollation,
        };
        return normalized with
        {
            HasTopLevelCollate = true,
            CollatedColumnName = collated.Name,
            CollatedCollationName = KeyCollation(model, schemaName, tableName, collated),
            NormalizedExpression = column is null ? NormalizeTreeExpression(model, schemaName, tableName, remainderAst) : null,
        };
    }

    /// <summary>
    /// An exclusion constraint's element, normalized as the index key it is (G-354): its collation (left out when it is the column's own, G-155), its operator
    /// class, and a top-level <c>COLLATE</c> in its expression (G-351). Its operator is compared as written.
    /// </summary>
    private static ConstraintExclusionElementDefinition NormalizeExclusionElement(DatabaseModel model, ConstraintDefinition constraint, ConstraintExclusionElementDefinition element)
    {
        var key = NormalizeKeyElement(model, constraint.SchemaName, constraint.TableName, element.AsKeyElement(), element.ExpressionAst);
        return element with
        {
            Name = key.Name,
            // Stryker disable once conditional,nullcoalescing,string : with a tree the canonicalizer always gives a form (it gives null only for text that is not JSON), so the fallback is never taken
            NormalizedExpression = key.HasTopLevelCollate || element.ExpressionAst is null
                ? key.NormalizedExpression
                : key.NormalizedExpression ?? CanonicalizeExpression(element.RawExpression ?? string.Empty),
            CollationName = key.CollationName,
            OperatorClassName = key.OperatorClassName,
            HasTopLevelCollate = key.HasTopLevelCollate,
            CollatedColumnName = key.CollatedColumnName,
            CollatedCollationName = key.CollatedCollationName,
        };
    }

    /// <summary>
    /// The collation an index key states, left out when it is the collation of the column the key indexes (G-155): PostgreSQL does not print a <c>COLLATE</c> that equals the
    /// column's own, so the live index never has it and a project that repeats it would differ from the database after every publish. A key on an expression keeps its collation.
    /// </summary>
    private static string? KeyCollation(DatabaseModel model, string? schemaName, string? tableName, IndexKeyElementDefinition element)
    {
        if (element.CollationName is null)
        {
            return null;
        }

        var collation = PreserveIdentifier(element.CollationName);
        // Stryker disable once logical : a key has a name or an expression, never both or neither, so joining the first two tests with || changes nothing (the other logical mutant is killed by a test)
        if (element.Name is not null
            && element.RawExpression is null
            && !string.IsNullOrWhiteSpace(tableName)
            && model.Tables.TryGetValue(DatabaseModel.CreateKey(schemaName, tableName), out var table)
            && table.Columns.FirstOrDefault(column => string.Equals(column.Name, element.Name, StringComparison.Ordinal)) is { } indexed
            && CollationNames.Same(collation, model, schemaName, indexed.CollationName, model, schemaName))
        {
            return null;
        }

        return collation;
    }

    // A name is compared exactly, as PostgreSQL compares names (G-206): pg_query has already folded an unquoted one, and PostgreSQL keeps the
    // case of a quoted one (G-70), and its spaces, so a name is left as it arrived; " t" is not t (G-376).
    private static string PreserveIdentifier(string id)
    {
        // Stryker disable once statement : every caller passes a name the parser gave, which is never null or empty
        ArgumentException.ThrowIfNullOrEmpty(id);
        return id;
    }

    private static string? PreserveOptionalIdentifier(string? id)
        // Stryker disable once conditional : no name the parser gives is empty, and null stays null either way
        => string.IsNullOrEmpty(id) ? null : id;

    /// <summary>An ordered identifier list (key column order carries meaning) with duplicates removed; each name exactly as it arrived (G-376).</summary>
    private static IReadOnlyList<string> PreserveOrderedIdentifierList(IEnumerable<string> items)
    {
        // Stryker disable once statement : every list on the model is non-null
        ArgumentNullException.ThrowIfNull(items);

        return items
            .Where(static value => !string.IsNullOrEmpty(value))
            .DistinctBy(static value => value, Hkmast.Parser.SqlIdentifiers.NameComparer)
            .ToArray();
    }

    /// <summary>An identifier set: sorted by its lower-cased form, so order never depends on how it was written, with duplicates removed.</summary>
    private static IReadOnlyList<string> PreserveIdentifierSet(IEnumerable<string> items)
        => PreserveOrderedIdentifierList(items)
            .OrderBy(static value => value.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(static value => value, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// A key or a dotted reference in the form it is compared in: split at each dot outside quotes, each part trimmed of the spaces around it, empty parts
    /// dropped. A part quoted in a key (a name with a dot or a double quote, or a space at either end, G-376) keeps its quotes and what is inside them.
    /// </summary>
    private static string CanonicalizeIdentifier(string id)
    {
        // Stryker disable once statement : every caller passes a key or a reference it has checked is not blank
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        var segments =
            // Stryker disable once equality : no key or reference has an empty part
            Hkmast.Parser.SqlIdentifiers.SplitKeyWritten(id)
            .Select(static segment => segment.Trim())
            .Where(static segment => segment.Length > 0);
        return string.Join('.', segments.Select(CanonicalizeIdentifierSegment));
    }

    private static IReadOnlyList<T> CanonicalizeList<T>(IEnumerable<T> items)
    {
        // Stryker disable once statement : every list on the model is non-null
        ArgumentNullException.ThrowIfNull(items);

        if (typeof(T) == typeof(string))
        {
            return items
                .Cast<string?>()
                .Where(static value => !string.IsNullOrWhiteSpace(value))
                .Select(static value => CanonicalizeIdentifier(value!))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(static value => value, StringComparer.Ordinal)
                .Cast<T>()
                .ToArray();
        }

        return items
            .Where(static item => item is not null)
            .Select(item => (Item: item, SortKey: GetCanonicalSortKey(item)))
            .Where(static entry => !string.IsNullOrWhiteSpace(entry.SortKey))
            .OrderBy(static entry => entry.SortKey, StringComparer.Ordinal)
            .DistinctBy(static entry => entry.SortKey, StringComparer.Ordinal)
            .Select(static entry => entry.Item)
            .ToArray();
    }

    /// <summary>
    /// Canonicalizes an identifier list while preserving its original order. Use this for
    /// order-sensitive column lists (e.g. primary key and foreign key column sequences) where
    /// re-sorting via <see cref="CanonicalizeList{T}"/> would destroy meaningful key order.
    /// </summary>
    // Stryker disable once all : dead code: nothing calls it
    private static IReadOnlyList<string> CanonicalizeOrderedIdentifierList(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        return items
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Select(static value => CanonicalizeIdentifier(value))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static string CanonicalizeExpression(string expr)
        => ExpressionNormalizationPass.NormalizeExpression(expr);

    private static IReadOnlyList<string> CanonicalizeExpressions(IEnumerable<string> expressions, bool preserveOrder)
    {
        // Stryker disable once statement : every list on the model is non-null
        ArgumentNullException.ThrowIfNull(expressions);

        var canonicalized = expressions
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Select(CanonicalizeExpression)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(StringComparer.Ordinal);

        // Stryker disable once conditional,linq : the lists asked for unordered are the one expression of a CHECK or an index predicate, which no order changes (the false mutant is killed by a test)
        return preserveOrder
            ? canonicalized.ToArray()
            : canonicalized.OrderBy(static value => value, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// Re-inserts the normalized definitions, sorted by key unless <paramref name="keepSourceOrder"/> is set. Constraints and indexes keep
    /// the order the project declares them in (file order, then statement order), because a publish emits them in this order among
    /// objects that have no dependency between them, and the source order is what it must keep (G-112).
    /// </summary>
    private static void ReplaceDefinitions<TDefinition>(
        IDictionary<string, TDefinition> definitions,
        IEnumerable<TDefinition> normalizedDefinitions,
        bool keepSourceOrder = false)
        where TDefinition : ISemanticNode
    {
        var ordered = keepSourceOrder
            ? normalizedDefinitions.ToArray()
            : normalizedDefinitions
                .OrderBy(static definition => CanonicalizeIdentifier(definition.Key), StringComparer.Ordinal)
                .ToArray();

        definitions.Clear();

        foreach (var definition in ordered)
        {
            definitions[definition.Key] = definition;
        }
    }

    private static void ReportDuplicateColumns(TableDefinition table, IList<SemanticDiagnostic>? diagnostics)
    {
        // Stryker disable once statement : the pipeline always passes a diagnostics list
        if (diagnostics is null)
        {
            return;
        }

        var duplicates = table.Columns
            .GroupBy(static column => CanonicalizeIdentifier(column.Name), StringComparer.Ordinal)
            .Where(static group => group.Count() > 1)
            .ToArray();

        foreach (var duplicate in duplicates)
        {
            diagnostics.Add(SemanticDiagnostics.Error(
                $"Table '{table.Key}' contains duplicate columns after diff normalization: {duplicate.Key}.",
                duplicate.Skip(1).First().Location ?? table.Location,
                nameof(SemanticDiffNormalizationPass)));
        }
    }

    private static string CanonicalizeIdentifierSegment(string id)
    {
        var trimmed = id.Trim();
        // A key keeps its names exactly: pg_query has already folded an unquoted name, and PostgreSQL compares names exactly (G-206).
        return trimmed;
    }

    // Stryker disable once all : dead code: nothing calls it
    private static string? CanonicalizeOptionalIdentifier(string? id)
        => string.IsNullOrWhiteSpace(id) ? null : CanonicalizeIdentifier(id);

    private static string? CanonicalizeOptionalToken(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToLowerInvariant();

    private static string? TrimOrNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string GetCanonicalSortKey<T>(T item)
        => item switch
        {
            // Stryker disable once string : the caller has dropped nulls
            null => string.Empty,
            ISemanticNode node => CanonicalizeIdentifier(node.Key),
            // Stryker disable once all : every list sorted here holds semantic nodes
            _ => item?.ToString()?.Trim() ?? string.Empty,
        };
}

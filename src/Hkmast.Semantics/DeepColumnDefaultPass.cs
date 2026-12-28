using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Binds what each column's <c>DEFAULT</c> refers to (functions, cast types, and any column it names) from pg_query's tree for the
/// expression, <see cref="ColumnNode.DefaultExpressionAst"/> (G-90 part 2). It used to find the <c>CREATE TABLE</c> statement and the
/// column's <c>DEFAULT</c> clause in the file's text with regular expressions and scan that text for names, so a default added by
/// <c>ALTER TABLE ... ADD COLUMN</c> (not in the <c>CREATE TABLE</c> text) was never read, and words had to be told apart from names by
/// keyword lists. In the tree a call is a <c>FuncCall</c>, a cast a <c>TypeCast</c>, a column a <c>ColumnRef</c>, and nothing inside a
/// string literal is any of them.
/// </summary>
internal sealed class DeepColumnDefaultPass
{
    private DatabaseModel _model = DatabaseModel.Empty;
    private TableDefinition? _currentTable;
    private ColumnKeyLookup? _columns;
    private readonly List<string> _columnReferences = [];

    public DatabaseModel Execute(DatabaseModel model, IEnumerable<SqlSyntaxTree> syntaxTrees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(syntaxTrees);

        _model = model;
        _columns = null;

        var tables = new Dictionary<string, TableDefinition>(model.Tables, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var diagnostics = new List<SemanticDiagnostic>(model.Diagnostics);

        foreach (var syntaxTree in syntaxTrees)
        {
            foreach (var tableNode in syntaxTree.Tables)
            {
                var tableKey = ResolveTableDefinitionKey(tableNode);
                if (!tables.TryGetValue(tableKey, out var tableDefinition))
                {
                    // Stryker disable once statement,string : DeclarationPass declares a table under every table node's key (a second definition of one shares the first's), so it is always found
                    diagnostics.Add(SemanticDiagnostics.Error(
                        $"Deep column default mapping could not find semantic table '{tableKey}'.",
                        SemanticLocation.Of(syntaxTree.FilePath, tableNode.Range),
                        nameof(DeepColumnDefaultPass)));
                    // Stryker disable once statement : every table is found (see above)
                    continue;
                }

                _currentTable = tableDefinition;

                // A column written twice, (a int, a int), is reported by ValidationPass, as PostgreSQL refuses it; here the first is the
                // one bound, as it would be anywhere a name is looked up (G-472: this used to throw, a crash, not a report).
                var columnsByKey = new Dictionary<string, ColumnDefinition>(Hkmast.Parser.SqlIdentifiers.NameComparer);
                foreach (var column in tableDefinition.Columns)
                {
                    columnsByKey.TryAdd(column.Key, column);
                }

                var bound = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);

                foreach (var columnNode in tableNode.Columns)
                {
                    var columnKey = ResolveColumnDefinitionKey(tableDefinition.SchemaName, tableDefinition.Name, columnNode.Name);
                    if (!columnsByKey.TryGetValue(columnKey, out var columnDefinition))
                    {
                        diagnostics.Add(SemanticDiagnostics.Error(
                            $"Deep column default mapping could not find semantic column '{columnKey}'.",
                            SemanticLocation.Of(syntaxTree.FilePath, columnNode.Range ?? tableNode.Range),
                            nameof(DeepColumnDefaultPass)));
                        continue;
                    }

                    if (!bound.Add(columnKey))
                    {
                        continue;
                    }

                    _columnReferences.Clear();

                    // A column written in an element of CREATE SCHEMA s finds its names in s first (G-415).
                    using var resolving = SchemaElementSearchPath.ResolvingNamesOf(columnNode);
                    var visitor = new SqlDependencyVisitor();
                    columnsByKey[columnKey] = MapDefaultExpression(columnNode, columnDefinition, visitor);

                    AddDiagnostics(columnNode, columnDefinition, visitor.Info, diagnostics);
                }

                var seen = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
                var updatedColumns = tableDefinition.Columns
                    .Select(column => seen.Add(column.Key) && columnsByKey.TryGetValue(column.Key, out var updatedColumn) ? updatedColumn : column)
                    .ToArray();

                // A type a column's default names (DEFAULT 'a'::"Mood") must exist when the table is created: the table carries it, as it carries the
                // column's own type, since the dependency graph reads a table's references and not its columns' (G-394).
                tables[tableKey] = tableDefinition with
                {
                    Columns = updatedColumns,
                    ReferencedTypes = Merge(tableDefinition.ReferencedTypes, updatedColumns.SelectMany(static column => column.ReferencedTypes)),
                };
            }
        }

        return model with
        {
            Tables = tables,
            Diagnostics = diagnostics,
        };
    }

    private ColumnDefinition MapDefaultExpression(ColumnNode node, ColumnDefinition definition, SqlDependencyVisitor visitor)
    {
        // No written default: nothing to bind. A SERIAL column's DEFAULT nextval(...) is synthesized by the parser, which gives it no
        // tree; its implicit owned sequence is synthesized separately in ColumnPass.
        if (string.IsNullOrWhiteSpace(node.DefaultExpressionAst))
        {
            return definition;
        }

        visitor.Visit(node);

        var references = ExpressionAstReader.Collect(node.DefaultExpressionAst);

        // PostgreSQL refuses every column reference in a DEFAULT, before it looks the name up ("cannot use column reference in DEFAULT
        // expression"): its own table's column, written bare or qualified, as much as a name that is nothing (G-472). Each is reported, and none
        // is bound as a dependency.
        foreach (var parts in references.Columns)
        {
            _columnReferences.Add(Hkmast.Parser.SqlIdentifiers.JoinKey(parts));
        }

        foreach (var function in references.Functions)
        {
            // Stryker disable once statement : DeepDependencyPass has already recorded every function a column's default calls, under the same name
            visitor.Info.AddFunction(function);
        }

        foreach (var type in references.Types)
        {
            visitor.Info.AddType(type);
        }

        return AttachDependencies(definition, visitor.Info) with
        {
            ReferencedOperators = OperatorReferences.Merge(definition.ReferencedOperators, OperatorReferences.Resolve(_model, references.OperatorUses, definition.SchemaName, OperandScope.ForTable(_currentTable))),
        };
    }

    private ColumnDefinition AttachDependencies(ColumnDefinition definition, DependencyInfo info)
    {
        var referencedTables = Merge(definition.ReferencedTables, info.ReferencedTables.Select(name => ResolveTableKey(definition.SchemaName, name)));
        var referencedColumns = Merge(definition.ReferencedColumns, info.ReferencedColumns.Select(name => ResolveColumnKey(definition.SchemaName, name)));
        var referencedTypes = Merge(definition.ReferencedTypes, info.ReferencedTypes.Select(name => ResolveTypeKey(definition.SchemaName, name)));
        var referencedFunctions = Merge(definition.ReferencedFunctions, info.ReferencedFunctions.Select(name => ResolveFunctionKey(definition.SchemaName, name)));

        return definition with
        {
            ReferencedTables = referencedTables,
            ReferencedColumns = referencedColumns,
            ReferencedTypes = referencedTypes,
            ReferencedFunctions = referencedFunctions,
        };
    }

    private void AddDiagnostics(
        ColumnNode node,
        ColumnDefinition definition,
        DependencyInfo info,
        ICollection<SemanticDiagnostic> diagnostics)
    {
        foreach (var tableReference in info.ReferencedTables)
        {
            if (TryResolveTableKey(node.SchemaName, tableReference, out _))
            {
                continue;
            }

            // Stryker disable once statement,string : unreachable: the only table recorded is the column's own (SqlDependencyVisitor.VisitColumn), which is always found
            AddDiagnostic(
                diagnostics,
                $"Column '{definition.Key}' default expression references missing table '{FormatReference(node.SchemaName, tableReference)}'.",
                nameof(DeepColumnDefaultPass),
                SchemaScopeSeverity.ForReference(_model, SchemaScopeSeverity.SchemaOfObjectReference(tableReference)), location: definition.Location);
        }

        foreach (var columnReference in _columnReferences.Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer))
        {
            AddDiagnostic(
                diagnostics,
                $"Column '{definition.Key}' default expression references column '{columnReference}': PostgreSQL does not allow a column reference in a DEFAULT.",
                nameof(DeepColumnDefaultPass),
                location: definition.Location);
        }
    }

    private static void AddDiagnostic(ICollection<SemanticDiagnostic> diagnostics, string message, string source, SemanticDiagnosticSeverity severity = SemanticDiagnosticSeverity.Error, SemanticLocation? location = null)
        => diagnostics.Add(severity == SemanticDiagnosticSeverity.Warning
            ? SemanticDiagnostics.Warning(message, location, source)
            : SemanticDiagnostics.Error(message, location, source));

    private bool TryResolveTableKey(string? schemaName, string? tableName, out string tableKey)
    {
        // Stryker disable once string : the only caller discards the key
        tableKey = string.Empty;

        if (string.IsNullOrWhiteSpace(tableName))
        {
            // Stryker disable once boolean : unreachable: the only table asked for is the column's own, by its name
            return false;
        }

        var normalizedTableName = tableName.Trim();
        // Stryker disable once all : the only table asked for is the column's own, by its bare name, and no table's key is a bare name, so this lookup never finds one
        if (_model.TryGetTable(normalizedTableName, out var directMatch) && directMatch is not null)
        {
            tableKey = directMatch.Key;
            return true;
        }

        // Stryker disable once all : the name is a bare name, with any dot in it inside quotes (AsReference), so it never has a separator
        if (Hkmast.Parser.SqlIdentifiers.FirstSeparator(normalizedTableName) >= 0)
        {
            tableKey = normalizedTableName;
            return _model.Tables.ContainsKey(tableKey);
        }

        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            tableKey = DatabaseModel.QualifyKey(schemaName, normalizedTableName);
            if (_model.Tables.ContainsKey(tableKey))
            {
                return true;
            }
        }

        // Stryker disable once all : unreachable: the column's own table is always found in its schema just above
        foreach (var table in _model.Tables.Values)
        {
            if (string.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(table.Name), normalizedTableName, StringComparison.Ordinal))
            {
                tableKey = table.Key;
                return true;
            }
        }

        // Stryker disable once statement : unreachable: the column's own table is always found in its schema above
        tableKey = normalizedTableName;
        // Stryker disable once boolean : unreachable: the column's own table is always found in its schema above
        return false;
    }

    private string ResolveTableKey(string? schemaName, string? name)
        => ResolveKey<TableDefinition>(name, schemaName, _model.TryGetTable);

    private string ResolveColumnKey(string? schemaName, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            // Stryker disable once string : DependencyInfo keeps no blank name, so every column here has one
            return string.Empty;
        }

        var reference = name.Trim();

        // One lookup over the model's columns per run of the pass, not a scan of them per reference (G-314).
        _columns ??= new ColumnKeyLookup(_model);
        if (_columns.Find(reference) is { } found)
        {
            return found.Key;
        }

        // Stryker disable once all : a column whose key is schema.reference has the table-qualified name reference, which Find above has already matched
        if (!string.IsNullOrWhiteSpace(schemaName) && _columns.FindByKey(DatabaseModel.QualifyKey(schemaName, reference)) is { } scoped)
        {
            return scoped.Key;
        }

        return reference;
    }

    private string ResolveTypeKey(string? schemaName, string? name)
        => ResolveKey<TypeDefinition>(name, schemaName, _model.TryGetType);

    private string ResolveFunctionKey(string? schemaName, string? name)
        => ResolveKey<FunctionDefinition>(name, schemaName, _model.TryGetFunction);

    private static IReadOnlyList<string> Merge(IEnumerable<string> current, IEnumerable<string> additional)
        => current
            .Concat(additional)
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
            .ToArray();

    // Stryker disable once string : the parser gives every table its name
    private static string ResolveTableDefinitionKey(TableNode node)
        => DatabaseModel.CreateKey(node.SchemaName, node.Name ?? "unknown_table");

    private static string ResolveColumnDefinitionKey(string? schemaName, string? tableName, string? columnName)
    {
        // Stryker disable once string : the parser gives every column its name
        var resolvedColumnName = columnName ?? "unknown_column";
        return DatabaseModel.CreateColumnKey(schemaName, tableName, resolvedColumnName);
    }

    private static string ResolveKey<TNode>(
        string? reference,
        string? schemaName,
        TryGetNode<TNode> tryGetNode)
        where TNode : class, ISemanticNode
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            // Stryker disable once string : DependencyInfo keeps no blank name, so every reference here has one
            return string.Empty;
        }

        var trimmedReference = reference.Trim();
        // Stryker disable once logical,equality,block : a node found by a key has that key (the lookup is ordinal), so returning the node's key is returning the reference, as the end of the method does
        if (tryGetNode(trimmedReference, out var node) && node is not null)
        {
            return node.Key;
        }

        // Stryker disable once string : a column's schema is never blank
        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            var schemaQualifiedReference = DatabaseModel.QualifyKey(schemaName, trimmedReference);
            // Stryker disable once logical : the lookup finds a node exactly when it gives one, so the two tests are true together or false together
            if (tryGetNode(schemaQualifiedReference, out node) && node is not null)
            {
                return node.Key;
            }
        }

        return trimmedReference;
    }

    // Stryker disable once all : used only by the missing-table report above, which no column reaches
    private static string FormatReference(string? schemaName, string reference)
        => Hkmast.Parser.SqlIdentifiers.FirstSeparator(reference) >= 0
            ? reference
            : string.IsNullOrWhiteSpace(schemaName)
                ? reference
                : DatabaseModel.QualifyKey(schemaName, reference);

    private delegate bool TryGetNode<TNode>(string key, out TNode? node)
        where TNode : class, ISemanticNode;
}

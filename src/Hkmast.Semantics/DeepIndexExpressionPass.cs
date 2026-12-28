using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Binds what an index refers to from the parser's structured index elements (G-90 part 3): each key element's column name, its
/// expression's pg_query tree (G-72), its operator class and collation, and the predicate's tree. It used to find the
/// <c>CREATE INDEX</c> statement in the file's text, split its key list on commas, and scan each part (and the <c>WHERE</c> clause,
/// when there was no tree) with regular expressions; only a key expression and a predicate with a tree were already read from it.
/// </summary>
internal sealed class DeepIndexExpressionPass
{
    private DatabaseModel _model = DatabaseModel.Empty;
    private TableDefinition? _currentTable;
    private ColumnKeyLookup? _columns;
    private bool _ownerIsMaterializedView;
    private readonly HashSet<string> _qualifiedColumnErrors = new(Hkmast.Parser.SqlIdentifiers.NameComparer);
    private readonly List<OperatorUse> _operatorUses = [];

    public DatabaseModel Execute(DatabaseModel model, IEnumerable<SqlSyntaxTree> syntaxTrees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(syntaxTrees);

        _model = model;
        _columns = null;

        var indexes = new Dictionary<string, IndexDefinition>(model.Indexes, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var diagnostics = new List<SemanticDiagnostic>(model.Diagnostics);

        foreach (var syntaxTree in syntaxTrees)
        {
            foreach (var indexNode in syntaxTree.Indexes)
            {
                var indexKey = IndexKeys.Find(indexes, indexNode);
                if (!indexes.TryGetValue(indexKey, out var indexDefinition))
                {
                    // Stryker disable once statement,string : DeclarationPass declares every index node, and IndexKeys.Find gives the key it was declared under, so it is always found
                    diagnostics.Add(SemanticDiagnostics.Error(
                        $"Deep index expression mapping could not find semantic index '{indexKey}'.",
                        SemanticLocation.Of(syntaxTree.FilePath, indexNode.Range),
                        nameof(DeepIndexExpressionPass)));
                    // Stryker disable once statement : every index is found (see above)
                    continue;
                }

                // An index written in an element of CREATE SCHEMA s finds its names in s first (G-415).
                using var resolving = SchemaElementSearchPath.ResolvingNamesOf(indexNode);
                _currentTable = TryResolveTableDefinition(indexNode.SchemaName, AsReference(indexNode.TableName));
                // The columns of a materialized view are its query's output columns, which are not modeled, so none can be checked (G-171).
                _ownerIsMaterializedView = _currentTable is null && _model.FindMaterializedView(indexNode.SchemaName, AsReference(indexNode.TableName)) is not null;
                _qualifiedColumnErrors.Clear();
                _operatorUses.Clear();

                var visitor = new SqlDependencyVisitor();
                visitor.Visit(indexNode);

                MapKeyElements(indexNode, visitor);
                if (indexNode.PredicateAst is not null)
                {
                    ApplyTreeReferences(ExpressionAstReader.Collect(indexNode.PredicateAst), visitor);
                }

                indexes[indexKey] = AttachDependencies(indexDefinition, visitor.Info) with
                {
                    ReferencedOperators = OperatorReferences.Merge(indexDefinition.ReferencedOperators, OperatorReferences.Resolve(_model, _operatorUses, indexDefinition.SchemaName, OperandScope.ForTable(_currentTable))),
                };
                var placedFrom = diagnostics.Count;
                AddDiagnostics(indexNode, diagnostics);
                SemanticDiagnostics.PlaceFrom(diagnostics, placedFrom, indexDefinition.Location);
            }
        }

        return model with
        {
            Indexes = indexes,
            Diagnostics = diagnostics,
        };
    }

    private void MapKeyElements(IndexNode node, SqlDependencyVisitor visitor)
    {
        foreach (var element in node.KeyElements)
        {
            if (element.ExpressionAst is not null)
            {
                ApplyTreeReferences(ExpressionAstReader.Collect(element.ExpressionAst), visitor);
            }
            else if (!string.IsNullOrWhiteSpace(element.Name))
            {
                AddOwnColumn(element.Name, visitor, wholeRowAllowed: false);
            }

            // An operator class is not a type (G-74): the built-in ones (text_pattern_ops, int4_ops) and an extension's (gin_trgm_ops)
            // are not in the model, and reporting them missing refused every such index. Only a name the project defines is recorded,
            // and the same for a collation.
            foreach (var name in new[] { element.OperatorClassName, element.CollationName })
            {
                if (!string.IsNullOrWhiteSpace(name) && IsProjectType(name))
                {
                    visitor.Info.AddType(name);
                }
            }
        }
    }

    private bool IsProjectType(string name)
    {
        var typeName = name.Split('.')[^1];
        return _model.Types.Values.Any(candidate => string.Equals(candidate.Name, typeName, StringComparison.Ordinal));
    }

    /// <summary>
    /// A bare name in an index is a column of its own table, as in PostgreSQL (G-470): it is recorded as that column's key, or as written when the
    /// table has no such column, so the binder reports it missing instead of finding another table's column of that name. An expression can also
    /// name the table itself (a whole-row reference) or a system column, which PostgreSQL checks on its own.
    /// </summary>
    private void AddOwnColumn(string name, SqlDependencyVisitor visitor, bool wholeRowAllowed)
    {
        if (_currentTable is null)
        {
            return;
        }

        if (_currentTable.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal)) is { } column)
        {
            visitor.Info.AddColumn(column.Key);
            return;
        }

        if (PostgreSqlSystemReferences.IsSystemColumn(name) || (wholeRowAllowed && string.Equals(_currentTable.Name, name, StringComparison.Ordinal)))
        {
            return;
        }

        visitor.Info.AddColumn(Hkmast.Parser.SqlIdentifiers.KeyPart(name));
    }

    /// <summary>Records what an expression's tree refers to, resolving columns against the index's table.</summary>
    private void ApplyTreeReferences(ExpressionAstReader.References references, SqlDependencyVisitor visitor)
    {
        foreach (var parts in references.Columns)
        {
            if (parts.Count == 1)
            {
                AddOwnColumn(parts[0], visitor, wholeRowAllowed: true);
                continue;
            }

            var qualifier = parts[^2];
            var columnName = parts[^1];
            if (TryResolveQualifiedColumnReference(qualifier, columnName, out var columnReference))
            {
                visitor.Info.AddColumn(columnReference);
            }
            else
            {
                var unresolvedReference = $"{qualifier}.{columnName}";
                visitor.Info.AddColumn(unresolvedReference);
                if (!_ownerIsMaterializedView)
                {
                    _qualifiedColumnErrors.Add(unresolvedReference);
                }
            }
        }

        _operatorUses.AddRange(references.OperatorUses);

        foreach (var function in references.Functions)
        {
            visitor.Info.AddFunction(function);
        }

        // Only a type the project defines is a dependency. PostgreSQL prints an implicit cast (<c>'x%'::text</c>) that the author never wrote,
        // so recording built-in types would make the same index differ between the project and the server.
        foreach (var type in references.Types)
        {
            if (IsProjectType(type))
            {
                visitor.Info.AddType(type);
            }
        }
    }

    private IndexDefinition AttachDependencies(IndexDefinition definition, DependencyInfo info)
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

    private void AddDiagnostics(IndexNode node, ICollection<SemanticDiagnostic> diagnostics)
    {
        // Stryker disable once nullcoalescing,string : an index always names its table, in a schema (its own, or its table's), and a catalog relation is known by that schema alone
        if (!PostgreSqlSystemReferences.IsBuiltInRelation(FormatReference(node.SchemaName, AsReference(node.TableName) ?? "<null>"))
            && !TryResolveTableKey(node.SchemaName, AsReference(node.TableName), out _)
            && _model.FindMaterializedView(node.SchemaName, AsReference(node.TableName)) is null)
        {
            AddDiagnostic(
                diagnostics,
                $"Index '{ResolveIndexDefinitionKey(node)}' references missing table '{FormatReference(node.SchemaName, AsReference(node.TableName) ?? "<null>")}'.",
                nameof(DeepIndexExpressionPass),
                SchemaScopeSeverity.ForReference(_model, node.SchemaName));
        }

        foreach (var columnReference in _qualifiedColumnErrors)
        {
            AddDiagnostic(
                diagnostics,
                $"Index '{ResolveIndexDefinitionKey(node)}' references missing column '{columnReference}'.",
                nameof(DeepIndexExpressionPass),
                SchemaScopeSeverity.ForReference(_model, SchemaScopeSeverity.SchemaOfColumnReference(columnReference)));
        }
    }

    private static void AddDiagnostic(ICollection<SemanticDiagnostic> diagnostics, string message, string source, SemanticDiagnosticSeverity severity = SemanticDiagnosticSeverity.Error, SemanticLocation? location = null)
        => diagnostics.Add(severity == SemanticDiagnosticSeverity.Warning
            ? SemanticDiagnostics.Warning(message, location, source)
            : SemanticDiagnostics.Error(message, location, source));

    private bool TryResolveQualifiedColumnReference(string qualifier, string columnName, out string columnReference)
    {
        // Stryker disable once string : the reference is read only when it is found, and the path that finds it sets it
        columnReference = string.Empty;

        if (_currentTable is null)
        {
            return false;
        }

        var validQualifiers = new[]
        {
            Hkmast.Parser.SqlIdentifiers.KeyPart(_currentTable.Name),
            _currentTable.Key,
            DatabaseModel.CreateKey(_currentTable.SchemaName, _currentTable.Name),
        };

        // A qualifier names the table exactly, case included, as in PostgreSQL (G-470).
        if (!validQualifiers.Any(candidate => string.Equals(candidate, qualifier, StringComparison.Ordinal)))
        {
            return false;
        }

        var column = _currentTable.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, columnName, StringComparison.Ordinal));
        if (column is null)
        {
            return false;
        }

        columnReference = column.Key;
        return true;
    }

    /// <summary>An index's table name as a reference is written (G-376): a name with a dot in it is quoted, so it is not read as schema and table.</summary>
    private static string? AsReference(string? tableName) => string.IsNullOrEmpty(tableName) ? tableName : Hkmast.Parser.SqlIdentifiers.KeyPart(tableName);

    private TableDefinition? TryResolveTableDefinition(string? schemaName, string? tableName)
        => TryResolveTableKey(schemaName, tableName, out var tableKey) && _model.Tables.TryGetValue(tableKey, out var table)
            ? table
            : null;

    private bool TryResolveTableKey(string? schemaName, string? tableName, out string tableKey)
    {
        // Stryker disable once string : the key is read only when the table is found, and every path that finds it sets the key
        tableKey = string.Empty;

        if (string.IsNullOrWhiteSpace(tableName))
        {
            // Stryker disable once boolean : an index always names its table
            return false;
        }

        var normalizedTableName = tableName.Trim();
        // Stryker disable once all : the name here is an index's table name as AsReference writes it, a bare name, and no table's key is a bare name, so this lookup never finds one
        if (_model.TryGetTable(normalizedTableName, out var directMatch) && directMatch is not null)
        {
            tableKey = directMatch.Key;
            return true;
        }

        // Stryker disable once all : the name here is a bare name, with any dot in it inside quotes (AsReference), so it never has a separator
        if (Hkmast.Parser.SqlIdentifiers.FirstSeparator(normalizedTableName) >= 0)
        {
            tableKey = normalizedTableName;
            return _model.Tables.ContainsKey(tableKey);
        }

        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            // An index's table is in the index's schema, and only there (G-470): a table of the same name in another schema is not it.
            tableKey = DatabaseModel.QualifyKey(schemaName, normalizedTableName);
            return _model.Tables.ContainsKey(tableKey);
        }

        foreach (var table in _model.Tables.Values)
        {
            if (string.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(table.Name), normalizedTableName, StringComparison.Ordinal))
            {
                tableKey = table.Key;
                return true;
            }
        }

        tableKey = normalizedTableName;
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

        // An index's expression can name only its own table's columns (G-229): a bare name, or one qualified by the table's name, is that table's column.
        // Searching every table first bound it to another table's column of the same name, and build refused the index.
        // Stryker disable once all : for an index on a table, every column recorded is already a column's key (MapKeyElements, ApplyTreeReferences), which the lookup below finds, or a qualified name the table's columns are not (a qualifier that is not the table's), which this block passes over too
        if (_currentTable is not null)
        {
            // The table's name and the column's are written as a key writes them, a name with a dot in it quoted (G-376); a column a key element
            // names is its bare name, which is matched as it is.
            var qualifier = Hkmast.Parser.SqlIdentifiers.KeyPart(_currentTable.Name) + ".";
            var columnName = Hkmast.Parser.SqlIdentifiers.FirstSeparator(reference) >= 0 && reference.StartsWith(qualifier, StringComparison.Ordinal)
                ? reference[qualifier.Length..]
                : reference;
            if (_currentTable.Columns.FirstOrDefault(column => Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(column.Name, reference)) is { } bare)
            {
                return bare.Key;
            }

            if (Hkmast.Parser.SqlIdentifiers.FirstSeparator(columnName) < 0
                && _currentTable.Columns.FirstOrDefault(column => Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(Hkmast.Parser.SqlIdentifiers.KeyPart(column.Name), columnName)) is { } own)
            {
                return own.Key;
            }
        }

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

    private static string ResolveIndexDefinitionKey(IndexNode node)
    {
        // Stryker disable once conditional,equality,string : the parser names every index (GeneratedIndexNames), so the name is never null
        var indexName = node.Name ?? (node.TableName is null ? "unknown_index" : $"{node.TableName}_idx");
        return DatabaseModel.CreateKey(node.SchemaName, indexName);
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

        // Stryker disable once string : an index's schema is never blank (its own, or its table's)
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

    private static string FormatReference(string? schemaName, string reference)
        => Hkmast.Parser.SqlIdentifiers.FirstSeparator(reference) >= 0
            ? reference
            : string.IsNullOrWhiteSpace(schemaName)
                ? reference
                : DatabaseModel.QualifyKey(schemaName, reference);

    private delegate bool TryGetNode<TNode>(string key, out TNode? node)
        where TNode : class, ISemanticNode;
}

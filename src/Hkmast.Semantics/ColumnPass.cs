using Hkmast.Parser;

namespace Hkmast.Semantics;

internal sealed class ColumnPass
{
    public DatabaseModel Execute(DatabaseModel model, IEnumerable<SqlSyntaxTree> syntaxTrees)
    {
        // Stryker disable once statement : the pass is internal and SemanticPipeline, its only caller, never passes null
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(syntaxTrees);

        var tables = new Dictionary<string, TableDefinition>(model.Tables, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var sequences = new Dictionary<string, SequenceDefinition>(model.Sequences, Hkmast.Parser.SqlIdentifiers.NameComparer);
        // Stryker disable once nullcoalescing : a copy of the trees holds the same trees in the same order, so the pass reads the same either way
        var syntaxTreeList = syntaxTrees as IReadOnlyList<SqlSyntaxTree> ?? syntaxTrees.ToArray();
        var relationNames = RelationNames(model, syntaxTreeList);

        foreach (var syntaxTree in syntaxTreeList)
        {
            foreach (var tableNode in syntaxTree.Nodes.OfType<TableNode>())
            {
                // Stryker disable once string : the parser gives every CREATE TABLE a name, so the fallback is never used
                var tableName = tableNode.Name ?? "unknown_table";
                var key = DatabaseModel.CreateKey(tableNode.SchemaName, tableName);
                if (!tables.TryGetValue(key, out var table))
                {
                    // Stryker disable once statement : DeclarationPass declares every TableNode under this same key, so the table is always found
                    continue;
                }

                tables[key] = AddImplicitOwnedSequences(MapColumns(syntaxTree, tableNode, table), tableNode.SchemaName, sequences, relationNames);
            }

            ApplyColumnComments(syntaxTree, tables);
        }

        ApplyPrimaryKeyImpliedNotNull(syntaxTreeList, tables);

        return model with
        {
            Tables = tables,
            Sequences = sequences,
        };
    }

    /// <summary>
    /// PostgreSQL forces <c>NOT NULL</c> on every primary-key column, whether the key is declared
    /// inline (<c>id bigint PRIMARY KEY</c>), at table level (<c>PRIMARY KEY (a, b)</c>), or later via
    /// <c>ALTER TABLE ... ADD PRIMARY KEY</c>, and the live catalog reports it as not nullable (G-39).
    /// A project column in the key is therefore marked <c>NOT NULL</c> so it compares equal to its
    /// deployed form; otherwise it re-diffs forever and <c>publish</c> would emit <c>DROP NOT NULL</c> on a
    /// primary-key column, which PostgreSQL rejects. That holds for a column written <c>NULL</c> too
    /// (G-425): PostgreSQL accepts <c>a integer NULL</c> beside a table-level <c>PRIMARY KEY (a)</c> and
    /// makes it <c>NOT NULL</c> all the same. Constraints are collected across all syntax trees because the
    /// key may be declared in a different statement or file than the table.
    /// </summary>
    private static void ApplyPrimaryKeyImpliedNotNull(
        IReadOnlyList<SqlSyntaxTree> syntaxTrees,
        IDictionary<string, TableDefinition> tables)
    {
        foreach (var constraintNode in syntaxTrees.SelectMany(static tree => tree.Nodes.OfType<ConstraintNode>()))
        {
            if (!IsPrimaryKey(constraintNode.ConstraintType)
                || constraintNode.KeyColumns.Count == 0
                || string.IsNullOrWhiteSpace(constraintNode.TableName))
            {
                continue;
            }

            var table = ResolveTable(constraintNode, tables);
            if (table is null)
            {
                continue;
            }

            var keyColumns = new HashSet<string>(constraintNode.KeyColumns, Hkmast.Parser.SqlIdentifiers.NameComparer);
            // Stryker disable once logical : a shortcut only: with no nullable key column the rebuild below gives the table the same columns
            if (!table.Columns.Any(column => column.IsNullable is not false && keyColumns.Contains(column.Name)))
            {
                // Stryker disable once statement : a shortcut only: with no nullable key column the rebuild below gives the table the same columns
                continue;
            }

            tables[table.Key] = table with
            {
                Columns = table.Columns
                    .Select(column => column.IsNullable is not false && keyColumns.Contains(column.Name)
                        ? column with { IsNullable = false }
                        : column)
                    .ToArray(),
            };
        }
    }

    private static bool IsPrimaryKey(string? constraintType)
        => constraintType?.Trim().Replace('_', ' ').ToUpperInvariant() is
            // Stryker disable once logical,string : the parser names every primary key CONSTR_PRIMARY (DefaultConstraintNamer), so this spelling is never matched
            "P" or
            // Stryker disable once string : the parser names every primary key CONSTR_PRIMARY (DefaultConstraintNamer), so this spelling is never matched
            "PK" or "CONSTR PRIMARY" or
            // Stryker disable once string : the parser names every primary key CONSTR_PRIMARY (DefaultConstraintNamer), so this spelling is never matched
            "PRIMARY KEY";

    private static TableDefinition? ResolveTable(ConstraintNode node, IDictionary<string, TableDefinition> tables)
    {
        if (tables.TryGetValue(DatabaseModel.CreateKey(node.SchemaName, node.TableName!), out var exactTable))
        {
            return exactTable;
        }

        // Stryker disable once conditional : the parser gives every node a schema (DefaultSchema.Apply), so the null-schema branch is never taken (the other way round is caught by ColumnPassSemanticsTests)
        return string.IsNullOrWhiteSpace(node.SchemaName)
            ?
                // Stryker disable once linq : the parser gives every node a schema (DefaultSchema.Apply), so this branch is never taken
                tables.Values.FirstOrDefault(candidate => string.Equals(candidate.Name, node.TableName, StringComparison.Ordinal))
            : null;
    }

    /// <summary>An identity option as <c>CREATE SEQUENCE</c> names it, and the <see cref="SequenceDefinition"/> property it sets (G-214).</summary>
    public static readonly IReadOnlyList<(string Option, string Property)> IdentityOptionProperties =
    [
        ("increment", nameof(SequenceDefinition.IncrementBy)),
        ("minvalue", nameof(SequenceDefinition.MinValue)),
        ("maxvalue", nameof(SequenceDefinition.MaxValue)),
        ("start", nameof(SequenceDefinition.StartValue)),
        ("cache", nameof(SequenceDefinition.CacheSize)),
        ("cycle", nameof(SequenceDefinition.Cycle)),
        ("unlogged", nameof(SequenceDefinition.IsUnlogged)),
        ("logged", nameof(SequenceDefinition.IsUnlogged)),
    ];

    /// <summary>
    /// The key of every relation the project declares (a table, a view or materialized view, a sequence, an index, a composite type, and the index of a key or
    /// an exclusion constraint), the names PostgreSQL's <c>ChooseRelationName</c> steps past when it names a serial's or an identity's sequence (G-476).
    /// </summary>
    private static HashSet<string> RelationNames(DatabaseModel model, IReadOnlyList<SqlSyntaxTree> trees)
    {
        var names = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        names.UnionWith(model.Tables.Keys);
        names.UnionWith(model.Views.Keys);
        names.UnionWith(model.Sequences.Keys);
        names.UnionWith(model.Indexes.Keys);
        // A composite type is still "user-defined" here (DeepTypeStructurePass tells the kinds apart later), so it is read from its statement.
        names.UnionWith(trees
            .SelectMany(static tree => tree.Types)
            .Where(static type => type.Name is not null && string.Equals(type.Form, "composite", StringComparison.Ordinal))
            .Select(static type => DatabaseModel.CreateKey(type.SchemaName, type.Name!)));
        names.UnionWith(trees
            .SelectMany(static tree => tree.Nodes.OfType<ConstraintNode>())
            .Where(static constraint => constraint.Name is not null && constraint.ConstraintType?.Trim().ToUpperInvariant() is "CONSTR_PRIMARY" or "CONSTR_UNIQUE" or "CONSTR_EXCLUSION")
            .Select(static constraint => DatabaseModel.CreateKey(constraint.SchemaName, constraint.Name!)));
        return names;
    }

    /// <summary>
    /// The sequence PostgreSQL makes for each <c>serial</c> or identity column, named as PostgreSQL names it: <c>&lt;table&gt;_&lt;column&gt;_seq</c>, clipped to 63
    /// bytes, then <c>..._seq1</c> and so on while a relation in the schema has the name (G-476: a sequence already called <c>t_a_seq</c> was taken as the serial's,
    /// so the serial had none of its own, where PostgreSQL makes <c>t_a_seq1</c>). A serial's default names the sequence chosen.
    /// </summary>
    private static TableDefinition AddImplicitOwnedSequences(
        TableDefinition table,
        string? schemaName,
        IDictionary<string, SequenceDefinition> sequences,
        HashSet<string> relationNames)
    {
        var columns = table.Columns.ToArray();
        for (var index = 0; index < columns.Length; index++)
        {
            var column = columns[index];
            if (!column.IsSerial && string.IsNullOrWhiteSpace(column.IdentityGeneration))
            {
                continue;
            }

            var firstName = GeneratedSequenceNames.First(table.Name, column.Name);
            var sequenceName = GeneratedSequenceNames.Choose(table.Name, column.Name, name => relationNames.Contains(DatabaseModel.CreateKey(schemaName, name)));
            var key = DatabaseModel.CreateKey(schemaName, sequenceName);
            var steppedPast = GeneratedSequenceNames.Candidates(table.Name, column.Name)
                .TakeWhile(name => !string.Equals(name, sequenceName, StringComparison.Ordinal))
                .Select(name => DatabaseModel.CreateKey(schemaName, name))
                .ToArray();
            relationNames.Add(key);
            if (column.IsSerial && !string.Equals(sequenceName, firstName, StringComparison.Ordinal) && column.RawDefaultExpression is { } serialDefault)
            {
                columns[index] = column = column with { RawDefaultExpression = GeneratedSequenceNames.RenameInSerialDefault(serialDefault, firstName, sequenceName) };
            }

            var sequence = new SequenceDefinition(
                key,
                sequenceName,
                schemaName,
                ReferencedTables: [],
                ReferencedColumns: [],
                ReferencedTypes: [],
                ReferencedFunctions: [],
                ResolvedTables: [],
                ResolvedColumns: [],
                ResolvedTypes: [],
                ResolvedFunctions: [])
            {
                OwnedByTable = table.Key,
                OwnedByColumn = column.Name,
                DataType = column.RawType,
                // Stryker disable once logical : a column reaches here as a serial or an identity, never both (PostgreSQL refuses a default on an identity), so both forms agree
                IsIdentityOwned = !column.IsSerial && !string.IsNullOrWhiteSpace(column.IdentityGeneration),
                NamesSteppedPast = steppedPast,
                // PostgreSQL makes a serial's or an identity's sequence unlogged with an unlogged table (G-224).
                IsUnlogged = table.IsUnlogged,
                IncrementBy = "1",
                MinValue = "1",
                MaxValue = GetSequenceMaxValue(column.RawType),
                StartValue = "1",
                CacheSize = "1",
            };

            if (sequence.IsIdentityOwned)
            {
                // An identity's sequence has the options its column states and PostgreSQL's defaults for the rest, which are not compared (G-214).
                var options = column.DeclarationNode?.IdentityOptions;
                string? Option(string name) => options is not null && options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;
                sequence = sequence with
                {
                    IncrementBy = Option("increment"),
                    MinValue = Option("minvalue"),
                    MaxValue = Option("maxvalue"),
                    StartValue = Option("start"),
                    CacheSize = Option("cache"),
                    Cycle = Option("cycle") is { } cycle && bool.TryParse(cycle, out var cycles) ? cycles : null,
                    // UNLOGGED or LOGGED among the identity's options says whether its sequence is logged whatever the table is (G-294).
                    IsUnlogged = Option("unlogged") is not null ? true : Option("logged") is not null ? false : sequence.IsUnlogged,
                    // NO MINVALUE and NO MAXVALUE are stated with no value (G-462): compared against the type's limit, which the default below fills in.
                    IdentityStatedOptions = new HashSet<string>(
                        IdentityOptionProperties.Where(pair => options is not null && options.ContainsKey(pair.Option)).Select(static pair => pair.Property),
                        StringComparer.Ordinal),
                };

                // The rest are PostgreSQL's defaults for the type and direction, which the sequence has; they are kept, not compared.
                var effective = sequence.GetEffectiveOptions();
                sequence = sequence with
                {
                    IncrementBy = sequence.IncrementBy ?? effective.IncrementBy,
                    MinValue = sequence.MinValue ?? effective.MinValue,
                    MaxValue = sequence.MaxValue ?? effective.MaxValue,
                    StartValue = sequence.StartValue ?? effective.StartValue,
                    CacheSize = sequence.CacheSize ?? effective.CacheSize,
                };
            }

            sequences[key] = sequence;
        }

        return table with { Columns = columns };
    }

    // A declared integer column reaches here as pg_catalog.int4 and a serial one as integer; both must give the int4 maximum
    // (matching only the plain spellings gave every identity integer sequence the bigint maximum) (G-57).
    private static string GetSequenceMaxValue(string? dataType)
        => ColumnTypeNormalizer.NormalizeBaseType(dataType) switch
        {
            "int2" => "32767",
            "int4" => "2147483647",
            _ => "9223372036854775807",
        };

    private static void ApplyColumnComments(SqlSyntaxTree syntaxTree, IDictionary<string, TableDefinition> tables)
    {
        foreach (var commentNode in syntaxTree.ObjectComments.Where(static node => node.ObjectKind == "Column"))
        {
            // Stryker disable once string : COMMENT ON COLUMN always names its table, so the fallback is never used
            var tableKey = DatabaseModel.CreateKey(commentNode.SchemaName, commentNode.TableName ?? string.Empty);
            var table = tables.TryGetValue(tableKey, out var exactTable)
                ? exactTable
                : tables.Values.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, commentNode.TableName, StringComparison.Ordinal)
                    && (
                        // Stryker disable once logical : the parser gives every comment a schema (DefaultSchema.Apply), so the comment's schema is never null
                        commentNode.SchemaName is null || string.Equals(candidate.SchemaName, commentNode.SchemaName, StringComparison.Ordinal)));

            if (table is null)
            {
                continue;
            }

            var columnIndex = -1;
            for (var i = 0; i < table.Columns.Count; i++)
            {
                if (string.Equals(table.Columns[i].Name, commentNode.ColumnName, StringComparison.Ordinal))
                {
                    columnIndex = i;
                    // Stryker disable once statement : a table's column names are unique (PostgreSQL refuses a duplicate; ValidationPass reports one), so no later column matches
                    break;
                }
            }

            if (columnIndex < 0)
            {
                // A child's or a partition's comment on a column it only takes from its parent is its own (G-468): applied once the column is there.
                if (table.InheritsFrom.Count > 0 || !string.IsNullOrWhiteSpace(table.PartitionOfTableName))
                {
                    tables[table.Key] = table with
                    {
                        InheritedColumnComments = new Dictionary<string, string?>(table.InheritedColumnComments, StringComparer.Ordinal)
                        {
                            // Stryker disable once string : COMMENT ON COLUMN always names its column, so the fallback is never used
                            [commentNode.ColumnName ?? string.Empty] = commentNode.CommentText,
                        },
                    };
                }

                continue;
            }

            var updatedColumns = table.Columns.ToArray();
            updatedColumns[columnIndex] = updatedColumns[columnIndex] with { Comment = commentNode.CommentText };
            tables[table.Key] = table with { Columns = updatedColumns };
        }
    }

    private static TableDefinition MapColumns(SqlSyntaxTree tree, TableNode tableNode, TableDefinition table)
    {
        // A column is placed at its name, or, when it has no place of its own (copied by LIKE), at its table's statement (G-309e).
        var columns = tableNode.Columns
            .Select(column => MapColumn(column) with
            {
                Location = SemanticLocation.Of(tree.FilePath, column.Range ?? tableNode.Range),
                TypeLocation = SemanticLocation.Of(tree.FilePath, column.TypeRange),
            })
            .ToArray();

        return table with
        {
            Columns = columns,
        };
    }

    private static ColumnDefinition MapColumn(ColumnNode columnNode)
    {
        // Stryker disable once string : the parser gives every column a name, so the fallback is never used
        var columnName = columnNode.Name ?? "unknown_column";
        var tableName = columnNode.TableName;
        var schemaName = columnNode.SchemaName;
        // Stryker disable once nullcoalescing : a column node's RawType and DataType are always set together to the same text (the parser, SearchPathQualifier, TypedTableExpansion), so either gives the type
        var rawType = columnNode.RawType ?? columnNode.DataType;
        // Stryker disable once conditional : the parser finds no "storage" in a ColumnDef (PostgreSQL's grammar sets only storage_name) and LIKE copies none, so StorageParameters is always null here
        var storageParameters = columnNode.StorageParameters is null
            ? null
            : new Dictionary<string, string>(columnNode.StorageParameters, StringComparer.OrdinalIgnoreCase);
        var key = DatabaseModel.CreateColumnKey(schemaName, tableName, columnName);

        // TODO: Capture richer PostgreSQL collation semantics once collation definitions participate in semantic binding.
        // TODO: Capture structured storage-parameter semantics beyond shallow key/value copying when downstream consumers are defined.
        // TODO: Capture richer generated-column semantics (PostgreSQL 12+) once expression trees are modeled structurally.
        return new ColumnDefinition(
            key,
            columnName,
            schemaName,
            tableName,
            rawType,
            rawType,
            columnNode.IsNullable,
            columnNode.RawDefaultExpression,
            columnNode.IsGenerated,
            columnNode.GeneratedExpression,
            columnNode.CollationName,
            storageParameters,
            ReferencedTables: [],
            ReferencedColumns: [],
            ReferencedTypes: [],
            ReferencedFunctions: [],
            ResolvedTables: [],
            ResolvedColumns: [],
            ResolvedTypes: [],
            ResolvedFunctions: [],
            columnNode.IdentityGeneration,
            columnNode.IsSerial,
            columnNode.RenamedFrom)
        {
            DeclarationNode = columnNode,
            WrittenType = columnNode.WrittenType,
            IdentityOptionsText = columnNode.IdentityOptionsText,
            Storage = columnNode.Storage,
            IsStorageSetByAlter = columnNode.IsStorageSetByAlter,
            IsAddedByAlter = columnNode.IsAddedByAlter,
            IsNotNullSetApart = columnNode.IsNotNullSetApart,
            Compression = columnNode.Compression,
            ForeignOptions = ForeignOptionDefinition.From(columnNode.ForeignOptions),
            TypeModifiers = columnNode.TypeModifiers,
            ArrayDimensions = columnNode.ArrayDimensions,
            IntervalFields = columnNode.IntervalFields,
            IsVirtual = columnNode.IsVirtual,
            NotNullIsNotValid = columnNode.NotNullIsNotValid,
            CopiedByLike = columnNode.CopiedByLike,
            NotNullConstraintName = columnNode.NotNullConstraintName,
            NotNullName = columnNode.NotNullName,
            NotNullNoInherit = columnNode.NotNullNoInherit,
        };
    }
}

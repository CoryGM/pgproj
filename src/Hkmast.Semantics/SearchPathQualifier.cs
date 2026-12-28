using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// Gives an unqualified reference the schema PostgreSQL finds it in through the project's <c>searchPath</c> (G-93), before anything is
/// declared or keyed. A declaration's own unqualified name is created in the first schema of the path (the parser gave it that), but a
/// name that refers to an existing object is looked up along the path: <c>REFERENCES region</c>, <c>CREATE INDEX ... ON region</c>,
/// <c>ALTER TABLE region</c>, a trigger's or policy's table, a comment's or grant's target, a partition's parent, the table of extended statistics or of a
/// publication, the object of an <c>ALTER TEXT SEARCH</c> (G-498) or of an <c>OWNER TO</c>, whatever its kind (G-499). A routine named with its argument types is the first with those
/// types, each looked up along the path too (G-501). A type name is looked up so as well, and the function of a trigger,
/// an operator, a cast or an aggregate, by the argument types PostgreSQL looks for (G-502). PostgreSQL resolves these once, when the object is created, and the
/// live database reads them back qualified with that schema unless it is <c>public</c> (the path the live read runs under). So with
/// <c>searchPath: ["shop", "public"]</c>, <c>f(m mood)</c> is <c>f(m shop.mood)</c>, and a routine's key, a column's type, and a trigger's
/// function match what the database reads back. A name found in <c>public</c> first, one not found on the path, and a built-in type are
/// left as written; with the default path (<c>public</c> alone) nothing changes. A name found only off the path is reported by
/// <see cref="SearchPathValidationPass"/>.
/// </summary>
internal static class SearchPathQualifier
{
    private static readonly SymbolTable BuiltIns = new(DatabaseModel.Empty);

    /// <summary>
    /// <paramref name="schemaSearchPaths"/> gives a schema whose objects resolve along a path of their own (G-290: a tenant template in its stand-in schema): a node is
    /// qualified along the path of the schema it is in, else along <paramref name="searchPath"/>.
    /// </summary>
    public static IReadOnlyList<SqlSyntaxTree> Apply(
        IReadOnlyList<SqlSyntaxTree> trees,
        IReadOnlyList<string> searchPath,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? schemaSearchPaths = null)
    {
        ArgumentNullException.ThrowIfNull(trees);
        ArgumentNullException.ThrowIfNull(searchPath);

        var paths = schemaSearchPaths ?? new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        // An element of CREATE SCHEMA s finds its names in s first (G-415), whatever the project's path is.
        // Stryker disable once linq,string : only skips work: All does not depend on order (Prepend or Append), and with public and pg_catalog alone on every path the walk would leave every name as written (Qualify keeps a name found in public, nothing is declared in pg_catalog, and the parser already put an unqualified declaration in the path's first schema); the All/Any mutants here are killed by SearchPathQualifierTests
        if (paths.Values.Prepend(searchPath).All(static path => path.All(static schema => string.Equals(schema, "public", StringComparison.Ordinal) || string.Equals(schema, "pg_catalog", StringComparison.Ordinal)))
            && !trees.Any(static tree => tree.Nodes.Any(static node => node.SchemaElementOf is not null)))
        {
            return trees;
        }

        var qualifier = new Qualifier(trees, searchPath, paths);
        return trees.Select(tree => tree with { Nodes = tree.Nodes.Select(qualifier.Apply).ToArray() }).ToArray();
    }

    private sealed class Qualifier
    {
        // A trigger's function takes none: what it is given is text it reads for itself.
        private static readonly IReadOnlyList<string> NoArguments = [];

        private readonly IReadOnlyList<string> _projectSearchPath;
        private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _schemaSearchPaths;
        private IReadOnlyList<string> _searchPath;
        private readonly Dictionary<string, HashSet<string>> _typeSchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _functionSchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _relationSchemas = new(StringComparer.Ordinal);

        // What a LIKE source can be: a relation or a composite type, which PostgreSQL finds as one kind (a composite type is a pg_class row), so the first
        // schema of the path with either wins (G-474).
        private readonly Dictionary<string, HashSet<string>> _likeSourceSchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _sequenceSchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _procedureSchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _indexSchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _collationSchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _statisticsSchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _textSearchDictionarySchemas = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _textSearchConfigurationSchemas = new(StringComparer.Ordinal);

        // By name and operand types (OperatorNames.CreateKey without a schema): an operator is the first of the path with both, so one of the name for other types
        // in an earlier schema does not hide it (G-499).
        private readonly Dictionary<string, HashSet<string>> _operatorSchemas = new(StringComparer.Ordinal);

        // The routines of a name, of every kind, with their argument types in canonical form: PostgreSQL finds the first routine of the path with the name and the types, and only
        // then asks whether it is the kind the statement names (G-501).
        private readonly Dictionary<string, List<(string Schema, string[] Types)>> _overloads = new(StringComparer.Ordinal);

        public Qualifier(IReadOnlyList<SqlSyntaxTree> trees, IReadOnlyList<string> searchPath, IReadOnlyDictionary<string, IReadOnlyList<string>> schemaSearchPaths)
        {
            _projectSearchPath = searchPath;
            _schemaSearchPaths = schemaSearchPaths;
            _searchPath = searchPath;
            foreach (var node in trees.SelectMany(static tree => tree.Nodes))
            {
                switch (node)
                {
                    // A table's or view's row type is a type too.
                    // Stryker disable once logical : the parser gives every declaration a name and a schema, so either condition alone is the same
                    case TableNode or ViewNode when node.Name is not null && node.SchemaName is not null:
                        Add(_typeSchemas, node.Name, node.SchemaName);
                        Add(_relationSchemas, node.Name, node.SchemaName);
                        Add(_likeSourceSchemas, node.Name, node.SchemaName);
                        break;
                    // Stryker disable once logical : the parser gives every declaration a name and a schema, so either condition alone is the same
                    case TypeNode or DomainNode when node.Name is not null && node.SchemaName is not null:
                        Add(_typeSchemas, node.Name, node.SchemaName);
                        if (node is TypeNode { Form: "composite" })
                        {
                            Add(_likeSourceSchemas, node.Name, node.SchemaName);
                        }

                        break;
                    // Stryker disable once logical : the parser gives every declaration a name and a schema, so either condition alone is the same
                    case SequenceNode when node.Name is not null && node.SchemaName is not null:
                        Add(_sequenceSchemas, node.Name, node.SchemaName);
                        break;
                    // Stryker disable once logical : the parser gives every declaration a name and a schema, so either condition alone is the same
                    case ProcedureNode when node.Name is not null && node.SchemaName is not null:
                        Add(_procedureSchemas, node.Name, node.SchemaName);
                        break;
                    // Stryker disable once logical : the parser gives every declaration a name and a schema, so either condition alone is the same
                    case AggregateNode when node.Name is not null && node.SchemaName is not null:
                        Add(_functionSchemas, node.Name, node.SchemaName);
                        break;
                    // Stryker disable once logical : the parser gives every declaration a name and a schema, so either condition alone is the same
                    case FunctionNode when node.Name is not null && node.SchemaName is not null:
                        Add(_functionSchemas, node.Name, node.SchemaName);
                        break;
                    // A comment (G-496), an owner (G-499), or for the last two an ALTER TEXT SEARCH (G-498), names one of these four without its schema here.
                    case CollationNode { Name: { } name, SchemaName: { } schemaName }:
                        Add(_collationSchemas, name, schemaName);
                        break;
                    case StatisticsNode { Name: { } name, SchemaName: { } schemaName }:
                        Add(_statisticsSchemas, name, schemaName);
                        break;
                    case TextSearchDictionaryNode { Name: { } name, SchemaName: { } schemaName }:
                        Add(_textSearchDictionarySchemas, name, schemaName);
                        break;
                    case TextSearchConfigurationNode { Name: { } name, SchemaName: { } schemaName }:
                        Add(_textSearchConfigurationSchemas, name, schemaName);
                        break;
                }
            }

            // An index is in its table's schema, so an unqualified index is where its table is found.
            foreach (var index in trees.SelectMany(static tree => tree.Nodes).OfType<IndexNode>().Where(static index => index.Name is not null))
            {
                _searchPath = PathFor(index);
                if (ResolveReference(index.SchemaName, index.IsSchemaDefaulted, index.TableName, _relationSchemas) is { } schema)
                {
                    Add(_indexSchemas, index.Name!, schema);
                }
            }

            // An operator's operand types and a routine's argument types are names of their own, found once every type is known.
            foreach (var node in trees.SelectMany(static tree => tree.Nodes))
            {
                if (node is not { Name: { } name, SchemaName: { } schemaName })
                {
                    continue;
                }

                _searchPath = PathFor(node);
                switch (node)
                {
                    case OperatorNode @operator:
                        Add(_operatorSchemas, OperatorNames.CreateKey(null, name, QualifyType(@operator.LeftType), QualifyType(@operator.RightType)), schemaName);
                        break;
                    case FunctionNode { Signature: { } signature }:
                        AddOverload(name, schemaName, ArgumentTypes(signature));
                        break;
                    case ProcedureNode { Signature: { } signature }:
                        AddOverload(name, schemaName, ArgumentTypes(signature));
                        break;
                    case AggregateNode aggregate:
                        AddOverload(name, schemaName, AggregateArgumentTypes(aggregate));
                        break;
                }
            }
        }

        public SqlNode Apply(SqlNode node)
        {
            _searchPath = PathFor(node);
            return Qualify(node);
        }

        private IReadOnlyList<string> PathFor(string? schemaName)
            => schemaName is not null && _schemaSearchPaths.TryGetValue(schemaName, out var path) ? path : _projectSearchPath;

        /// <summary>An element of <c>CREATE SCHEMA s</c> resolves along <c>s</c> and then the path of its schema (G-415); any other node along the latter.</summary>
        private IReadOnlyList<string> PathFor(SqlNode node)
            => node.SchemaElementOf is { } element ? SchemaElementSearchPath.Prepend(element, PathFor(element)) : PathFor(node.SchemaName);

        private SqlNode Qualify(SqlNode node)
            => node switch
            {
                TableNode table => table with
                {
                    Columns = table.Columns.Select(QualifyColumn).ToArray(),
                    PartitionOfSchemaName = ResolveReference(table.PartitionOfSchemaName, table.IsPartitionOfSchemaDefaulted, table.PartitionOfTableName, _relationSchemas),
                    InheritsFrom = table.InheritsFrom
                        .Select(parent => parent with { SchemaName = ResolveReference(parent.SchemaName, parent.IsSchemaDefaulted, parent.Name, _relationSchemas) })
                        .ToArray(),
                    // A LIKE source is a table, a view, or a composite type (G-221), whichever the path reaches first (G-474).
                    LikeClauses = table.LikeClauses
                        .Select(like => like with
                        {
                            SchemaName = ResolveReference(like.SchemaName, like.IsSchemaDefaulted, like.Name, _likeSourceSchemas),
                        })
                        .ToArray(),
                },
                ColumnNode column => QualifyColumn(column) with { SchemaName = OnTable(column, column.TableName) },
                AlterTableAddColumnNode addColumn => addColumn with
                {
                    SchemaName = OnTable(addColumn, addColumn.TableName),
                    Column = QualifyColumn(addColumn.Column) with { SchemaName = OnTable(addColumn, addColumn.TableName) },
                },
                AlterTableRowSecurityNode rowSecurity => rowSecurity with { SchemaName = OnTable(rowSecurity, rowSecurity.TableName) },
                AlterTableColumnDefaultNode columnDefault => columnDefault with { SchemaName = OnTable(columnDefault, columnDefault.TableName) },
                AlterTableAddIdentityNode addIdentity => addIdentity with { SchemaName = OnTable(addIdentity, addIdentity.TableName) },
                AlterTableColumnStorageNode columnStorage => columnStorage with { SchemaName = OnTable(columnStorage, columnStorage.TableName) },
                AlterTableColumnOptionsNode columnOptions => columnOptions with { SchemaName = OnTable(columnOptions, columnOptions.TableName) },
                AlterTableAttachPartitionNode attach => attach with
                {
                    SchemaName = OnTable(attach, attach.TableName),
                    ChildSchemaName = ResolveReference(attach.ChildSchemaName, attach.IsChildSchemaDefaulted, attach.ChildName, _relationSchemas),
                },
                AlterIndexAttachPartitionNode attachIndex => attachIndex with
                {
                    SchemaName = ResolveReference(attachIndex.SchemaName, attachIndex.IsSchemaDefaulted, attachIndex.IndexName, _indexSchemas),
                    ChildSchemaName = ResolveReference(attachIndex.ChildSchemaName, attachIndex.IsChildSchemaDefaulted, attachIndex.ChildIndexName, _indexSchemas),
                },
                AlterTableObjectStateNode objectState => objectState with { SchemaName = OnTable(objectState, objectState.TableName) },
                AlterTableClusterOnNode clusterOn => clusterOn with { SchemaName = OnTable(clusterOn, clusterOn.TableName) },
                AlterTableReplicaIdentityNode replicaIdentity => replicaIdentity with { SchemaName = OnTable(replicaIdentity, replicaIdentity.TableName) },
                AlterSequenceOwnedByNode ownedBy => ownedBy with { SchemaName = ResolveReference(ownedBy.SchemaName, ownedBy.IsSchemaDefaulted, ownedBy.Name, _sequenceSchemas) },
                UnsupportedAlterTableNode unsupported => unsupported with { SchemaName = OnTable(unsupported, unsupported.TableName) },
                NotNullConstraintNode notNull => notNull with { SchemaName = OnTable(notNull, notNull.TableName) },
                ConstraintNode constraint => constraint with
                {
                    SchemaName = OnTable(constraint, constraint.TableName),
                    ForeignKeyReferencedSchemaName = ResolveReference(
                        constraint.ForeignKeyReferencedSchemaName,
                        constraint.IsForeignKeyReferencedSchemaDefaulted,
                        constraint.ForeignKeyReferencedTableName,
                        _relationSchemas),
                },
                IndexNode index => index with { SchemaName = OnTable(index, index.TableName) },
                PolicyNode policy => policy with { SchemaName = OnTable(policy, policy.TableName) },
                RuleNode rule => rule with { SchemaName = OnTable(rule, rule.TableName) },
                ObjectCommentNode { ObjectKind: "Function" or "Procedure" or "Aggregate" or "Routine", ArgumentsUnspecified: false, TableName: { } routineName } comment
                    => QualifyRoutineComment(comment, routineName),
                ObjectCommentNode comment => comment with { SchemaName = ResolveReference(comment.SchemaName, comment.IsSchemaDefaulted, comment.TableName, CommentTargets(comment.ObjectKind)) },
                OwnerNode { ObjectKind: "Operator", ObjectName: { } operatorName } owner => QualifyOperatorOwner(owner, operatorName),
                OwnerNode { ArgumentTypes: { } argumentTypes, ObjectName: { } routineName } owner => QualifyRoutineOwner(owner, routineName, argumentTypes),
                OwnerNode owner => owner with { SchemaName = ResolveReference(owner.SchemaName, owner.IsSchemaDefaulted, owner.ObjectName, OwnerTargets(owner.ObjectKind)) },
                GrantNode grant => grant with
                {
                    Targets = grant.Targets
                        .Select(target => target.ArgumentTypes is { } argumentTypes
                            ? QualifyRoutineTarget(target, argumentTypes, GrantTargets(grant.ObjectKind))
                            : target with { SchemaName = ResolveReference(target.SchemaName, target.IsSchemaDefaulted, target.Name, GrantTargets(grant.ObjectKind)) })
                        .ToArray(),
                },
                StatisticsNode statistics => statistics with
                {
                    TableSchemaName = ResolveReference(statistics.TableSchemaName, statistics.IsTableSchemaDefaulted, statistics.TableName, _relationSchemas),
                },
                PublicationNode publication => publication with { Tables = publication.Tables.Select(QualifyPublicationTable).ToArray() },
                AlterPublicationNode alterPublication => alterPublication with { Tables = alterPublication.Tables.Select(QualifyPublicationTable).ToArray() },
                TextSearchDictionaryAlterNode dictionary => dictionary with { SchemaName = ResolveReference(dictionary.SchemaName, dictionary.IsSchemaDefaulted, dictionary.Name, _textSearchDictionarySchemas) },
                TextSearchMappingNode mapping => mapping with { SchemaName = ResolveReference(mapping.SchemaName, mapping.IsSchemaDefaulted, mapping.Name, _textSearchConfigurationSchemas) },
                FunctionNode function => function with { Signature = QualifySignature(function.Signature) },
                ProcedureNode procedure => procedure with { Signature = QualifySignature(procedure.Signature) },
                DomainNode domain => domain with { BaseType = QualifyType(domain.BaseType) },
                AlterDomainCheckNode alterDomain => alterDomain with { SchemaName = ResolveReference(alterDomain.SchemaName, alterDomain.IsSchemaDefaulted, alterDomain.DomainName, _typeSchemas) },
                TypeNode type => type with
                {
                    CompositeFieldTypes = type.CompositeFieldTypes.Select(field => field with { BaseType = QualifyType(field.BaseType) }).ToArray(),
                    RangeSubtype = type.RangeSubtype is { } subtype ? subtype with { BaseType = QualifyType(subtype.BaseType) } : null,
                },
                TriggerNode trigger => trigger with
                {
                    SchemaName = OnTable(trigger, trigger.TableName),
                    FunctionName = QualifyFunction(trigger.FunctionName, NoArguments),
                },
                EventTriggerNode eventTrigger => eventTrigger with { FunctionName = QualifyFunction(eventTrigger.FunctionName, NoArguments) },
                AggregateNode aggregate => aggregate with
                {
                    Arguments = aggregate.Arguments.Select(QualifyArgument).ToArray(),
                    Options = aggregate.Options.ToDictionary(
                        static option => option.Key,
                        option => AggregateOptions.FunctionOptions.Contains(option.Key)
                            ? QualifyAggregateFunction(aggregate, option.Key, option.Value)
                            : AggregateOptions.TypeOptions.Contains(option.Key)
                                ? QualifyType(option.Value) ?? option.Value
                                : option.Value,
                        StringComparer.Ordinal),
                },
                OperatorNode @operator => @operator with
                {
                    LeftType = QualifyType(@operator.LeftType),
                    RightType = QualifyType(@operator.RightType),
                    FunctionName = QualifyFunction(@operator.FunctionName, QualifyTypes(new[] { @operator.LeftType, @operator.RightType }.OfType<string>())),
                    RestrictFunction = QualifyFunction(@operator.RestrictFunction, ["internal", "oid", "internal", "integer"]),
                    // PostgreSQL still takes the four-argument form of a join estimator from before 8.4.
                    JoinFunction = QualifyFunction(@operator.JoinFunction, ["internal", "oid", "internal", "smallint", "internal"], ["internal", "oid", "internal", "smallint"]),
                },
                CastNode cast => cast with
                {
                    SourceType = QualifyType(cast.SourceType),
                    TargetType = QualifyType(cast.TargetType),
                    // Written without argument types, it is found once every file is declared (CastFunctionDeclarations, G-504).
                    FunctionName = cast.FunctionArgumentsUnspecified ? cast.FunctionName : QualifyFunction(cast.FunctionName, QualifyTypes(cast.FunctionArguments)),
                    FunctionArguments = cast.FunctionArguments.Select(argument => QualifyType(argument) ?? argument).ToArray(),
                },
                _ => node,
            };

        private PublicationTableNode QualifyPublicationTable(PublicationTableNode table)
            => table with { SchemaName = ResolveReference(table.SchemaName, table.IsSchemaDefaulted, table.TableName, _relationSchemas) };

        private OwnerNode QualifyOperatorOwner(OwnerNode owner, string name)
        {
            var leftType = QualifyType(owner.LeftType);
            var rightType = QualifyType(owner.RightType);
            return owner with
            {
                LeftType = leftType,
                RightType = rightType,
                SchemaName = ResolveReference(owner.SchemaName, owner.IsSchemaDefaulted, OperatorNames.CreateKey(null, name, leftType, rightType), _operatorSchemas),
            };
        }

        private OwnerNode QualifyRoutineOwner(OwnerNode owner, string name, IReadOnlyList<string> argumentTypes)
        {
            var types = QualifyTypes(argumentTypes);
            return owner with { ArgumentTypes = types, SchemaName = ResolveRoutine(owner.SchemaName, owner.IsSchemaDefaulted, name, types, OwnerTargets(owner.ObjectKind)) };
        }

        private ObjectCommentNode QualifyRoutineComment(ObjectCommentNode comment, string name)
        {
            // No types at all is a routine with no arguments: f(), or an aggregate's (*).
            string[] types = comment.ArgumentTypeSignature is { } signature ? QualifyTypes(DatabaseModel.SplitArgumentTypeSignature(signature)) : [];
            return comment with
            {
                ArgumentTypeSignature = types.Length == 0 ? null : string.Join(", ", types),
                SchemaName = ResolveRoutine(comment.SchemaName, comment.IsSchemaDefaulted, name, types, CommentTargets(comment.ObjectKind)),
            };
        }

        private GrantTarget QualifyRoutineTarget(GrantTarget target, IReadOnlyList<string> argumentTypes, Dictionary<string, HashSet<string>>? named)
        {
            var types = QualifyTypes(argumentTypes);
            return target with { ArgumentTypes = types, SchemaName = ResolveRoutine(target.SchemaName, target.IsSchemaDefaulted, target.Name, types, named) };
        }

        private string[] QualifyTypes(IEnumerable<string> types) => types.Select(type => QualifyType(type.Trim()) ?? type).ToArray();

        /// <summary>
        /// The schema of a routine named with its argument types: the first of the path with a routine of that name and those types. When there is none, the first with one of the
        /// name (<paramref name="named"/>), whose overloads the message about it lists.
        /// </summary>
        private string? ResolveRoutine(string? schema, bool defaulted, string name, IEnumerable<string> argumentTypes, Dictionary<string, HashSet<string>>? named)
        {
            return defaulted && FindOverload(name, argumentTypes, static (parameter, type) => parameter == type) is { } found
                ? found
                : ResolveReference(schema, defaulted, name, named);
        }

        /// <summary>The first schema of the path with a routine of the name whose argument types each match, or null.</summary>
        private string? FindOverload(string name, IEnumerable<string> argumentTypes, Func<string, string, bool> matches)
        {
            if (!_overloads.TryGetValue(name, out var overloads))
            {
                return null;
            }

            var types = argumentTypes.Select(RoutineTypeNames.Canonicalize).ToArray();
            return _searchPath.FirstOrDefault(schema => overloads.Any(overload => overload.Schema == schema
                && overload.Types.Length == types.Length
                && overload.Types.Zip(types).All(pair => matches(pair.First, pair.Second))));
        }

        /// <summary>
        /// The function a statement runs, found by the argument types PostgreSQL looks for (<paramref name="signatures"/>, in the order it tries them), all already looked up along the path
        /// (G-502). When the project declares none with those types, the name alone decides, unless PostgreSQL has a function of that name of its own.
        /// </summary>
        private string? QualifyFunction(string? written, params IReadOnlyList<string>[] signatures) => QualifyFunction(written, static (parameter, type) => parameter == type, signatures);

        private string? QualifyFunction(string? written, Func<string, string, bool> matches, IReadOnlyList<string>[] signatures)
        {
            if (written is null || written.Contains('.', StringComparison.Ordinal) || written.Contains('"', StringComparison.Ordinal))
            {
                return written;
            }

            var name = written.Trim();
            var schema = signatures.Select(types => FindOverload(name, types, static (parameter, type) => parameter == type) ?? FindOverload(name, types, matches))
                .FirstOrDefault(static found => found is not null);
            if (schema is null)
            {
                return BuiltInFunctions.IsBuiltIn(name) ? written : Qualify(written, _functionSchemas, isType: false);
            }

            // A name in public is left as written, as everywhere, unless an earlier schema has another function of the name: what reads the name later would take that one.
            return string.Equals(schema, "public", StringComparison.Ordinal) && string.Equals(ResolveReference(null, true, name, _functionSchemas), schema, StringComparison.Ordinal)
                ? written
                : $"{schema}.{name}";
        }

        /// <summary>
        /// An aggregate's function, by the arguments PostgreSQL calls it with. It takes one whose parameters are those types first, then one that accepts them, such as a polymorphic one.
        /// </summary>
        private string QualifyAggregateFunction(AggregateNode aggregate, string option, string written)
        {
            var arguments = AggregateArgumentTypes(aggregate);
            var direct = arguments.Take(Math.Max(aggregate.DirectArgumentCount, 0));
            var aggregated = arguments.Skip(Math.Max(aggregate.DirectArgumentCount, 0));
            var state = QualifyType(aggregate.Options.GetValueOrDefault(option.StartsWith('m') ? "mstype" : "stype")) ?? string.Empty;
            string[] types = option switch
            {
                "sfunc" or "msfunc" or "minvfunc" => [state, .. aggregated],
                "finalfunc" => [state, .. IsSet(aggregate, "finalfunc_extra") ? arguments : direct],
                "mfinalfunc" => [state, .. IsSet(aggregate, "mfinalfunc_extra") ? arguments : direct],
                "combinefunc" => [state, state],
                "serialfunc" => ["internal"],
                _ => ["bytea", "internal"],
            };
            return QualifyFunction(written, Accepts, [types]) ?? written;
        }

        private static bool IsSet(AggregateNode aggregate, string flag)
            => aggregate.Options.TryGetValue(flag, out var value) && !string.Equals(value, "false", StringComparison.OrdinalIgnoreCase);

        /// <summary>Whether a parameter takes an argument of the type without a conversion: a polymorphic one, or <c>text</c> a <c>varchar</c>.</summary>
        private static bool Accepts(string parameter, string type)
            => parameter == type
                || parameter switch
                {
                    "anyarray" or "anycompatiblearray" => type.EndsWith("[]", StringComparison.Ordinal),
                    "any" or "anyelement" or "anynonarray" or "anyenum" or "anyrange" or "anymultirange"
                        or "anycompatible" or "anycompatiblenonarray" or "anycompatiblerange" or "anycompatiblemultirange" => true,
                    "text" => type == "varchar",
                    _ => false,
                };

        private string[] ArgumentTypes(RoutineSignature signature)
            => signature.Parameters.Where(static parameter => parameter.IsArgument).Select(parameter => QualifyType(parameter.DataType) ?? "text").ToArray();

        private string[] AggregateArgumentTypes(AggregateNode aggregate)
            => aggregate.Arguments.Select(argument => QualifyArgument(argument)).Select(static argument => argument.StartsWith("VARIADIC ", StringComparison.Ordinal) ? argument["VARIADIC ".Length..] : argument).ToArray();

        private void AddOverload(string name, string schema, IEnumerable<string> types)
        {
            if (!_overloads.TryGetValue(name, out var overloads))
            {
                _overloads[name] = overloads = [];
            }

            overloads.Add((schema, types.Select(RoutineTypeNames.Canonicalize).ToArray()));
        }

        private ColumnNode QualifyColumn(ColumnNode column) => column with { DataType = QualifyType(column.DataType), RawType = QualifyType(column.RawType) };

        /// <summary>The schema of the table a node names, found along the path when it was not written.</summary>
        private string? OnTable(SqlNode node, string? tableName) => ResolveReference(node.SchemaName, node.IsSchemaDefaulted, tableName, _relationSchemas);

        /// <summary>
        /// For a reference whose schema was not written, the first schema of the path that has an object of that name; otherwise, or when no
        /// schema on the path has one, the schema it already has.
        /// </summary>
        private string? ResolveReference(string? schema, bool defaulted, string? name, Dictionary<string, HashSet<string>>? declared)
            => defaulted && name is not null && declared is not null && declared.TryGetValue(name, out var schemas)
                ? _searchPath.FirstOrDefault(schemas.Contains) ?? schema
                : schema;

        private Dictionary<string, HashSet<string>>? CommentTargets(string objectKind)
            => objectKind.ToUpperInvariant() switch
            {
                "TABLE" or "COLUMN" or "VIEW" or
                    // Stryker disable once string : the parser reads COMMENT ON MATERIALIZED VIEW as kind View, so this spelling never comes
                    "MATERIALIZEDVIEW" or
                    // Stryker disable once string : the parser reads COMMENT ON MATERIALIZED VIEW as kind View, so this spelling never comes
                    "MATERIALIZED VIEW" or
                    // On a table (or, for a trigger, a view), which is what the statement names (G-496).
                    "CONSTRAINT" or "TRIGGER" or "POLICY" => _relationSchemas,
                "COLLATION" => _collationSchemas,
                "STATISTICS" => _statisticsSchemas,
                "TEXTSEARCHDICTIONARY" => _textSearchDictionarySchemas,
                "TEXTSEARCHCONFIGURATION" => _textSearchConfigurationSchemas,
                "FUNCTION" or "AGGREGATE" => _functionSchemas,
                "PROCEDURE" => _procedureSchemas,
                "ROUTINE" => Merge(_functionSchemas, _procedureSchemas),
                "SEQUENCE" => _sequenceSchemas,
                "TYPE" or
                    // Stryker disable once string : the parser reads COMMENT ON DOMAIN as kind Type (one pg_type row, G-302), so this spelling never comes
                    "DOMAIN" => _typeSchemas,
                "INDEX" => _indexSchemas,
                _ => null,
            };

        private Dictionary<string, HashSet<string>>? OwnerTargets(string objectKind)
            => objectKind switch
            {
                "Table" or "View" or "MaterializedView" => _relationSchemas,
                "Sequence" => _sequenceSchemas,
                "Function" or "Aggregate" => _functionSchemas,
                "Procedure" => _procedureSchemas,
                "Type" or "Domain" => _typeSchemas,
                "Collation" => _collationSchemas,
                "Statistics" => _statisticsSchemas,
                "TextSearchDictionary" => _textSearchDictionarySchemas,
                "TextSearchConfiguration" => _textSearchConfigurationSchemas,
                _ => null,
            };

        private Dictionary<string, HashSet<string>>? GrantTargets(string objectKind)
            => objectKind.ToLowerInvariant() switch
            {
                "table" => Merge(_relationSchemas, _sequenceSchemas),
                "sequence" => _sequenceSchemas,
                "function" => _functionSchemas,
                "procedure" => _procedureSchemas,
                "routine" => Merge(_functionSchemas, _procedureSchemas),
                // A domain is a type: GRANT ... ON TYPE names one too (G-337).
                "type" or "domain" => _typeSchemas,
                _ => null,
            };

        private static Dictionary<string, HashSet<string>> Merge(Dictionary<string, HashSet<string>> first, Dictionary<string, HashSet<string>> second)
        {
            var merged = first.ToDictionary(static pair => pair.Key, static pair => new HashSet<string>(pair.Value, StringComparer.Ordinal), StringComparer.Ordinal);
            foreach (var (name, schemas) in second)
            {
                foreach (var schema in schemas)
                {
                    Add(merged, name, schema);
                }
            }

            return merged;
        }

        private RoutineSignature? QualifySignature(RoutineSignature? signature)
            // Stryker disable once conditional : the parser gives every function and procedure a signature (ExtractRoutineSignature never returns null), so the null arm is never taken
            => signature is null
                ? null
                : signature with
                {
                    Parameters = signature.Parameters.Select(parameter => parameter with { DataType = QualifyType(parameter.DataType) }).ToArray(),
                    ReturnType = QualifyType(signature.ReturnType),
                };

        private string? QualifyType(string? typeName) => Qualify(typeName, _typeSchemas, isType: true);

        /// <summary>An aggregate's argument type, keeping a <c>VARIADIC </c> marker in front (G-130).</summary>
        private string QualifyArgument(string argument)
            => argument.StartsWith("VARIADIC ", StringComparison.Ordinal)
                ? "VARIADIC " + (QualifyType(argument["VARIADIC ".Length..]) ??
                    // Stryker disable once string : QualifyType returns null only for a null name, so this fallback is never taken
                    argument["VARIADIC ".Length..])
                : QualifyType(argument) ?? argument;

        /// <summary>The name with the schema the path finds it in, when that is not <c>public</c>; otherwise the name as written.</summary>
        private string? Qualify(string? written, Dictionary<string, HashSet<string>> declared, bool isType)
        {
            if (string.IsNullOrWhiteSpace(written))
            {
                return written;
            }

            var name = written.Trim();
            var suffix = string.Empty;
            while (isType && name.EndsWith("[]", StringComparison.Ordinal))
            {
                suffix += "[]";
                name = name[..^2].TrimEnd();
            }

            if (name.Contains('.', StringComparison.Ordinal) || name.Contains('"', StringComparison.Ordinal)
                || (isType && BuiltIns.IsKnownBuiltInType(name))
                || !declared.TryGetValue(name, out var schemas))
            {
                return written;
            }

            var schema = _searchPath.FirstOrDefault(schemas.Contains);
            return schema is null || string.Equals(schema, "public", StringComparison.Ordinal)
                ? written
                : $"{schema}.{name}{suffix}";
        }

        private static void Add(Dictionary<string, HashSet<string>> declared, string name, string schema)
        {
            if (!declared.TryGetValue(name, out var schemas))
            {
                declared[name] = schemas = new HashSet<string>(StringComparer.Ordinal);
            }

            schemas.Add(schema);
        }
    }
}

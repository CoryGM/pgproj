namespace Hkmast.Parser;

/// <summary>
/// The <c>ALTER</c> forms <c>pg_dump</c> writes for what <c>CREATE TABLE</c> could say (G-236): a column's default, identity, storage and compression, a table's
/// <c>ATTACH PARTITION</c>, and a sequence's <c>OWNED BY</c>. Each is folded into the node it changes before the semantic passes run, like <c>ADD COLUMN</c> (G-47), so the model
/// sees what <c>CREATE TABLE</c> or <c>CREATE SEQUENCE</c> would have made.
/// </summary>
public static partial class AlterTableColumnApplier
{
    private static void ApplyColumnChange(
        SqlNode statement,
        string? tableName,
        string? schemaName,
        string columnName,
        string action,
        int treeIndex,
        Dictionary<string, (int TreeIndex, int NodeIndex)> tables,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree,
        Func<ColumnNode, ColumnNode> change)
    {
        var target = Describe(schemaName, tableName ?? string.Empty);
        if (tableName is null || !tables.TryGetValue(Key(schemaName, tableName), out var location))
        {
            diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                SqlDiagnosticSeverity.Warning,
                $"ALTER TABLE {target} ALTER COLUMN {columnName} {action}: the project does not declare that table, so the action is ignored.",
                DiagnosticSource));
            return;
        }

        var table = (TableNode)nodesByTree[location.TreeIndex][location.NodeIndex];
        var index = table.Columns.ToList().FindIndex(column => string.Equals(column.Name, columnName, StringComparison.Ordinal));
        if (index < 0)
        {
            diagnosticsByTree[treeIndex].Add(MissingColumn(table, tables, statement,
                $"ALTER TABLE {target} ALTER COLUMN {columnName} {action}", columnName, "the project does not declare that column, so the action is ignored."));
            return;
        }

        var columns = table.Columns.ToArray();
        columns[index] = change(columns[index]);
        nodesByTree[location.TreeIndex][location.NodeIndex] = table with { Columns = columns };
    }

    /// <summary>
    /// <c>ALTER TABLE t ALTER COLUMN c ADD GENERATED ... AS IDENTITY</c>. PostgreSQL refuses it on a column that is not NOT NULL (G-490), by its definition, a constraint, or
    /// the primary key. <c>SET NOT NULL</c> counts too, but is not modeled and names no column here, so a table with one is not checked.
    /// </summary>
    private static void ApplyAddIdentity(
        AlterTableAddIdentityNode addIdentity,
        int treeIndex,
        Dictionary<string, (int TreeIndex, int NodeIndex)> tables,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        bool OnTable(string? schemaName, string? tableName)
            => tableName is not null && SqlIdentifiers.NameComparer.Equals(Key(schemaName, tableName), Key(addIdentity.SchemaName, addIdentity.TableName ?? string.Empty));

        ApplyColumnChange(addIdentity, addIdentity.TableName, addIdentity.SchemaName, addIdentity.ColumnName, "ADD GENERATED", treeIndex, tables, nodesByTree, diagnosticsByTree,
            column =>
            {
                var nodes = nodesByTree.SelectMany(static tree => tree);
                var isNotNull = column.IsNullable == false || nodes.Any(node => node switch
                {
                    ConstraintNode key => OnTable(key.SchemaName, key.TableName) && key.ConstraintType is "CONSTR_PRIMARY" && (key.KeyColumns.Count == 0 || key.KeyColumns.Contains(addIdentity.ColumnName, SqlIdentifiers.NameComparer)),
                    UnsupportedAlterTableNode alter => OnTable(alter.SchemaName, alter.TableName) && alter.Action.Contains("NOT NULL", StringComparison.Ordinal),
                    _ => false,
                });
                var problem = !isNotNull ? "must be declared NOT NULL before identity can be added"
                    : column.NotNullIsNotValid ? "has a NOT VALID NOT NULL constraint, which must be validated before identity can be added"
                    : null;
                if (problem is not null)
                {
                    diagnosticsByTree[treeIndex].Add(At(addIdentity, new SqlDiagnostic(
                        SqlDiagnosticSeverity.Error,
                        $"ALTER TABLE {Describe(addIdentity.SchemaName, addIdentity.TableName)} ALTER COLUMN {addIdentity.ColumnName} ADD GENERATED: column {SqlIdentifiers.KeyPart(addIdentity.ColumnName)} {problem}.",
                        DiagnosticSource)));
                }

                return column with
                {
                    IdentityGeneration = addIdentity.Generation,
                    IdentityOptions = addIdentity.Options,
                    IdentityOptionsText = addIdentity.OptionsText,
                    IsNullable = false,
                    IsNotNullSetApart = column.IsNotNullSetApart || column.IsNullable != false,
                };
            });
    }

    private static void ApplyAttachPartition(
        AlterTableAttachPartitionNode attach,
        int treeIndex,
        Dictionary<string, (int TreeIndex, int NodeIndex)> tables,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        var parent = Describe(attach.SchemaName, attach.TableName ?? string.Empty);
        var child = Describe(attach.ChildSchemaName, attach.ChildName);
        if (!tables.TryGetValue(Key(attach.ChildSchemaName, attach.ChildName), out var location))
        {
            diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                SqlDiagnosticSeverity.Warning,
                $"ALTER TABLE {parent} ATTACH PARTITION {child}: the project does not declare that table, so the action is ignored.",
                DiagnosticSource));
            return;
        }

        var table = (TableNode)nodesByTree[location.TreeIndex][location.NodeIndex];
        nodesByTree[location.TreeIndex][location.NodeIndex] = table with
        {
            PartitionOfSchemaName = attach.SchemaName,
            IsPartitionOfSchemaDefaulted = attach.IsSchemaDefaulted,
            PartitionOfTableName = attach.TableName,
            PartitionBoundRaw = attach.BoundRaw,
        };
    }

    private static void ApplySequenceOwnedBy(
        AlterSequenceOwnedByNode ownedBy,
        int treeIndex,
        Dictionary<string, (int TreeIndex, int NodeIndex)> sequences,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        if (ownedBy.Name is null || !sequences.TryGetValue(Key(ownedBy.SchemaName, ownedBy.Name), out var location))
        {
            diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                SqlDiagnosticSeverity.Warning,
                $"ALTER SEQUENCE {Describe(ownedBy.SchemaName, ownedBy.Name ?? string.Empty)} OWNED BY: the project does not declare that sequence, so the action is ignored.",
                DiagnosticSource));
            return;
        }

        var sequence = (SequenceNode)nodesByTree[location.TreeIndex][location.NodeIndex];
        var options = new Dictionary<string, string>(sequence.Options ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
        {
            ["owned_by"] = ownedBy.OwnedBy,
        };
        nodesByTree[location.TreeIndex][location.NodeIndex] = sequence with { Options = options };
    }

    /// <summary>
    /// <c>ALTER INDEX parent_idx ATTACH PARTITION child_idx</c> (G-236, G-414). A partition's index is an index of its own, tied to the parent's: the applier sets its
    /// <see cref="IndexNode.AttachedTo"/> to the parent index's key and leaves both as written, so an index <c>ON ONLY</c> the parent stays so and is deployed with each
    /// partition's index and its attach (a sub-partition's index attached to its partition's is a chain of such links). Whether the two are equivalent, and the child's
    /// table a partition of the parent's, is checked once the model is built (<c>PartitionIndexCheckPass</c>). A partition's primary key or unique constraint tied to the
    /// parent's keeps the handling it had (G-236, G-237): one with the name PostgreSQL gives a clone is dropped from the model, one with a name of its own is kept. An
    /// attach that names no index or key of the project is an error: what it ties cannot be deployed.
    /// </summary>
    private static void ApplyAttachIndex(AlterIndexAttachPartitionNode attach, int treeIndex, List<List<SqlNode>> nodesByTree, List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        var partitions = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var tree in nodesByTree)
        {
            foreach (var table in tree.OfType<TableNode>().Where(static table => table.PartitionOfTableName is not null && table.Name is not null))
            {
                partitions.Add(Key(table.SchemaName, table.Name!));
            }
        }

        var statement = $"ALTER INDEX {Describe(attach.SchemaName, attach.IndexName)} ATTACH PARTITION {Describe(attach.ChildSchemaName, attach.ChildIndexName)}";
        var parentKey = Key(attach.SchemaName, attach.IndexName ?? string.Empty);
        foreach (var nodes in nodesByTree)
        {
            var index = nodes.FindIndex(node =>
                (node is IndexNode { Name: { } indexName } candidate
                    && string.Equals(indexName, attach.ChildIndexName, StringComparison.Ordinal)
                    && string.Equals(candidate.SchemaName, attach.ChildSchemaName, StringComparison.Ordinal))
                || (node is ConstraintNode { Name: { } constraintName, TableName: not null } constraint
                    && string.Equals(constraintName, attach.ChildIndexName, StringComparison.Ordinal)
                    && string.Equals(constraint.SchemaName, attach.ChildSchemaName, StringComparison.Ordinal)
                    && IsKeyConstraint(constraint)));
            if (index < 0)
            {
                continue;
            }

            if (nodes[index] is IndexNode child)
            {
                if (child.AttachedTo is { } earlier && !Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(earlier, parentKey))
                {
                    diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                        SqlDiagnosticSeverity.Error,
                        $"{statement}: the index is attached to {earlier} already, and a partition's index can be attached to one parent index only.",
                        DiagnosticSource));
                    return;
                }

                nodes[index] = child with { AttachedTo = parentKey };
                return;
            }

            var key = (ConstraintNode)nodes[index];
            if (!partitions.Contains(Key(key.SchemaName, key.TableName!)))
            {
                diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                    SqlDiagnosticSeverity.Error,
                    $"{statement}: {Describe(key.SchemaName, key.TableName)} is not a partition, so its key cannot be attached to a partitioned table's index.",
                    DiagnosticSource));
                return;
            }

            // A partition's key constraint (G-237): PostgreSQL makes it from the parent's under a generated name, so only one with that name is dropped. One with another
            // name was created on the partition first and is adopted by the parent's key, so it is kept to be created first.
            if (IsGeneratedPartitionIndexName(key))
            {
                nodes.RemoveAt(index);
            }

            return;
        }

        diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
            SqlDiagnosticSeverity.Error,
            $"{statement}: the project declares no index {Describe(attach.ChildSchemaName, attach.ChildIndexName)}, nor a partition's primary key or unique constraint of that name, to attach.",
            DiagnosticSource));
    }

    /// <summary>True for a primary key, unique, or exclusion constraint, which has an index a partitioned table's key can adopt.</summary>
    private static bool IsKeyConstraint(ConstraintNode constraint)
        => constraint.ConstraintType is { } type
            && (type.Contains("PRIMARY", StringComparison.OrdinalIgnoreCase) || type.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) || type.Contains("EXCLU", StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the partition's index or key has the name PostgreSQL would give it (its table, columns, and <c>idx</c>/<c>pkey</c>/<c>key</c>, with a number while the name is taken).</summary>
    private static bool IsGeneratedPartitionIndexName(SqlNode node)
    {
        string? table;
        string? addition;
        string label;
        string? name;
        switch (node)
        {
            case IndexNode { TableName: { } indexTable } index:
                table = indexTable;
                addition = DefaultConstraintNamer.BuildAddition(TableLikeExpander.ChooseIndexColumnNames(
                    [.. index.KeyElements.Select(static element => element.Name ?? TableLikeExpander.FigureIndexColumnName(element.ExpressionAst)), .. index.IncludeColumns]));
                label = "idx";
                name = index.Name;
                break;
            case ConstraintNode constraint when DefaultConstraintNamer.TryGetNameParts(constraint, out var constraintTable, out var constraintAddition, out var constraintLabel):
                table = constraintTable;
                addition = constraintAddition;
                label = constraintLabel;
                name = constraint.Name;
                break;
            default:
                return true;
        }

        for (var pass = 0; pass < 100; pass++)
        {
            var candidate = DefaultConstraintNamer.MakeObjectName(table, addition, pass == 0 ? label : label + pass.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (string.Equals(candidate, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The trees with <see cref="DropInheritedChecks"/> alone, for a project with no <c>ALTER TABLE</c> to fold (G-494); the same list when it has no partition.</summary>
    private static IReadOnlyList<SqlSyntaxTree> WithoutInheritedChecks(IReadOnlyList<SqlSyntaxTree> trees)
    {
        if (!trees.Any(static tree => tree.Nodes.Any(static node => node is TableNode { PartitionOfTableName: not null })))
        {
            return trees;
        }

        var nodesByTree = trees.Select(static tree => tree.Nodes.ToList()).ToList();
        DropInheritedChecks(nodesByTree);
        return [.. trees.Select((tree, index) => tree with { Nodes = nodesByTree[index].ToArray() })];
    }

    /// <summary>
    /// A partition has the <c>CHECK</c> constraints of its ancestors under their names, and <c>pg_dump</c> writes them on the partition again. Created as a partition, that
    /// copy exists already, so a <c>CHECK</c> of a partition with the name of an ancestor's is that copy and is dropped from the model, not added a second time (G-236).
    /// </summary>
    private static void DropInheritedChecks(List<List<SqlNode>> nodesByTree)
    {
        var partitionOf = new Dictionary<string, string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var table in nodesByTree.SelectMany(static nodes => nodes).OfType<TableNode>().Where(static table => table.PartitionOfTableName is not null && table.Name is not null))
        {
            partitionOf[Key(table.SchemaName, table.Name!)] = Key(table.PartitionOfSchemaName, table.PartitionOfTableName!);
        }

        if (partitionOf.Count == 0)
        {
            return;
        }

        static bool IsCheck(ConstraintNode constraint)
            => string.Equals(constraint.ConstraintType, "CONSTR_CHECK", StringComparison.OrdinalIgnoreCase) || string.Equals(constraint.ConstraintType, "CHECK", StringComparison.OrdinalIgnoreCase);

        var parents = partitionOf.Values.ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var checksByTable = new Dictionary<string, HashSet<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        // The named ones first, whose names the unnamed ones then avoid.
        foreach (var constraint in nodesByTree.SelectMany(static nodes => nodes).OfType<ConstraintNode>().Where(static constraint => IsCheck(constraint) && constraint.TableName is not null)
            .OrderBy(static constraint => constraint.Name is null || constraint.IsNameGenerated))
        {
            var table = Key(constraint.SchemaName, constraint.TableName!);
            if (!checksByTable.TryGetValue(table, out var names))
            {
                names = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
                checksByTable[table] = names;
            }

            if (constraint.Name is not null)
            {
                names.Add(constraint.Name);
            }
            else if (parents.Contains(table) && DefaultConstraintNamer.TryGetNameParts(constraint, out var tableName, out var addition, out var label))
            {
                // The name PostgreSQL gives a parent's unnamed CHECK, which a partition's copy states (G-491).
                var number = 0;
                while (!names.Add(DefaultConstraintNamer.MakeObjectName(tableName, addition, number == 0 ? label : label + number.ToString(System.Globalization.CultureInfo.InvariantCulture))))
                {
                    number++;
                }
            }
        }

        bool Inherited(string table, string name)
        {
            var seen = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
            while (partitionOf.TryGetValue(table, out var parent) && seen.Add(parent))
            {
                if (checksByTable.TryGetValue(parent, out var names) && names.Contains(name))
                {
                    return true;
                }

                table = parent;
            }

            return false;
        }

        bool IsCopy(SqlNode node)
            => node is ConstraintNode { Name: { } name, TableName: { } tableName } constraint
                && IsCheck(constraint)
                && partitionOf.ContainsKey(Key(constraint.SchemaName, tableName))
                && Inherited(Key(constraint.SchemaName, tableName), name);

        var copies = nodesByTree.SelectMany(static nodes => nodes).Where(IsCopy).Cast<ConstraintNode>()
            .ToLookup(static constraint => Key(constraint.SchemaName, constraint.TableName!), Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var nodes in nodesByTree)
        {
            nodes.RemoveAll(IsCopy);
            for (var index = 0; index < nodes.Count; index++)
            {
                if (nodes[index] is TableNode { Name: { } name } table && copies.Contains(Key(table.SchemaName, name)))
                {
                    nodes[index] = table with { InheritedChecks = [.. table.InheritedChecks, .. copies[Key(table.SchemaName, name)]] };
                }
            }
        }
    }

    /// <summary>
    /// <c>ALTER TABLE t DISABLE TRIGGER x</c> and the like (G-257): sets the firing mode on the trigger or rule of that table and name, wherever in the project it is declared.
    /// </summary>
    private static bool ApplyObjectState(
        AlterTableObjectStateNode state,
        int treeIndex,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree,
        bool deferrable = false)
    {
        if (state.ObjectKind is "trigger" or "rule" && RefuseTriggerStateOnView(state, treeIndex, nodesByTree, diagnosticsByTree))
        {
            return true;
        }

        for (var tree = 0; tree < nodesByTree.Count; tree++)
        {
            var nodes = nodesByTree[tree];
            var index = nodes.FindIndex(node =>
                (state.ObjectKind == "trigger" && node is TriggerNode trigger
                    && string.Equals(trigger.Name, state.ObjectName, StringComparison.Ordinal)
                    && string.Equals(trigger.TableName, state.TableName, StringComparison.Ordinal)
                    && string.Equals(trigger.SchemaName, state.SchemaName, StringComparison.Ordinal))
                || (state.ObjectKind == "rule" && node is RuleNode rule
                    && string.Equals(rule.Name, state.ObjectName, StringComparison.Ordinal)
                    && string.Equals(rule.TableName, state.TableName, StringComparison.Ordinal)
                    && string.Equals(rule.SchemaName, state.SchemaName, StringComparison.Ordinal)));
            if (index < 0)
            {
                continue;
            }

            nodes[index] = nodes[index] switch
            {
                TriggerNode trigger => trigger with { EnabledState = state.State },
                RuleNode rule => rule with { EnabledState = state.State },
                var other => other,
            };
            return true;
        }

        if (deferrable)
        {
            return false;
        }

        diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
            SqlDiagnosticSeverity.Warning,
            $"ALTER TABLE {Describe(state.SchemaName, state.TableName ?? string.Empty)} {state.State} {state.ObjectKind.ToUpperInvariant()} {state.ObjectName}: the project does not declare that {state.ObjectKind}, so the action is ignored.",
            DiagnosticSource));
        return true;
    }

    /// <summary>
    /// <c>ALTER TABLE v { ENABLE | DISABLE | ENABLE REPLICA | ENABLE ALWAYS } { TRIGGER | RULE } ...</c> on a view or a materialized view (G-382): PostgreSQL accepts the trigger forms only for a
    /// table or a foreign table, and the rule forms only for a table, and fails the statement with 42809 otherwise, which would roll the publish back, so it is an error at build, reported at the
    /// statement. A plain <c>ENABLE</c> is refused too: PostgreSQL refuses it, and a view's trigger or rule is always enabled. Returns true when <paramref name="state"/> is about a view and has been
    /// reported.
    /// </summary>
    private static bool RefuseTriggerStateOnView(
        AlterTableObjectStateNode state,
        int treeIndex,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        var view = state.TableName is null
            ? null
            : nodesByTree.SelectMany(static nodes => nodes).OfType<ViewNode>().FirstOrDefault(candidate =>
                string.Equals(candidate.Name, state.TableName, StringComparison.Ordinal)
                && string.Equals(candidate.SchemaName, state.SchemaName, StringComparison.Ordinal));
        if (view is null)
        {
            return false;
        }

        var what = state.ObjectKind switch
        {
            AlterTableObjectStateNode.UserTriggersKind => "TRIGGER USER",
            AlterTableObjectStateNode.AllTriggersKind => "TRIGGER ALL",
            "rule" => $"RULE {state.ObjectName}",
            _ => $"TRIGGER {state.ObjectName}",
        };
        var (objects, allowed) = state.ObjectKind == "rule" ? ("rules", "only those of a table") : ("triggers", "only those of a table or a foreign table");
        var target = Describe(state.SchemaName, state.TableName);
        var kind = view.IsMaterialized ? "materialized view" : "view";
        var diagnostic = new SqlDiagnostic(
            SqlDiagnosticSeverity.Error,
            $"ALTER TABLE {target} {state.State} {what}: {target} is a {kind}, and PostgreSQL does not let the {objects} of a {kind} be enabled or disabled ({allowed}), so the publish would fail and be rolled back; remove the statement.",
            DiagnosticSource);
        if (state.Range is { } range)
        {
            diagnostic = diagnostic with { LineNumber = range.Line, Column = range.Column, EndLine = range.EndLine, EndColumn = range.EndColumn };
        }

        diagnosticsByTree[treeIndex].Add(diagnostic);
        return true;
    }

    /// <summary>
    /// <c>ALTER TABLE partition DISABLE TRIGGER name</c> where the partition declares no such trigger (G-293): PostgreSQL cloned it from the trigger of that name on the partition's parent, or the parent's
    /// parent, and the copy has a firing mode of its own. The mode is kept on the trigger the partition's ancestors declare, by partition. A table that is no partition's descendant of such a trigger
    /// gets the warning a missing trigger always did.
    /// </summary>
    private static void ApplyPartitionTriggerState(
        AlterTableObjectStateNode state,
        int treeIndex,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        var parents = new Dictionary<string, (string? Schema, string Table)>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var table in nodesByTree.SelectMany(static nodes => nodes).OfType<TableNode>().Where(static table => table.Name is not null && table.PartitionOfTableName is not null))
        {
            parents[Key(table.SchemaName, table.Name!)] = (table.PartitionOfSchemaName, table.PartitionOfTableName!);
        }

        var visited = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var current = state.TableName is null ? ((string? Schema, string Table)?)null : (state.SchemaName, state.TableName);
        var depth = 0;
        while (current is { } child && parents.TryGetValue(Key(child.Schema, child.Table), out var parent) && visited.Add(Key(child.Schema, child.Table)))
        {
            depth++;
            foreach (var nodes in nodesByTree)
            {
                var index = nodes.FindIndex(node => node is TriggerNode trigger
                    && string.Equals(trigger.Name, state.ObjectName, StringComparison.Ordinal)
                    && string.Equals(trigger.TableName, parent.Table, StringComparison.Ordinal)
                    && string.Equals(trigger.SchemaName, parent.Schema, StringComparison.Ordinal));
                if (index < 0)
                {
                    continue;
                }

                var owner = (TriggerNode)nodes[index];
                var states = owner.PartitionStates.Where(existing => !(string.Equals(existing.TableName, state.TableName, StringComparison.Ordinal) && string.Equals(existing.SchemaName, state.SchemaName, StringComparison.Ordinal))).ToList();
                states.Add(new PartitionTriggerState(state.SchemaName, state.TableName!, state.State, depth));
                nodes[index] = owner with { PartitionStates = [.. states.OrderBy(static item => item.Depth).ThenBy(static item => item.TableName, StringComparer.Ordinal)] };
                return;
            }

            current = parent;
        }

        diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
            SqlDiagnosticSeverity.Warning,
            $"ALTER TABLE {Describe(state.SchemaName, state.TableName ?? string.Empty)} {state.State} TRIGGER {state.ObjectName}: the project does not declare that trigger, so the action is ignored.",
            DiagnosticSource));
    }

    /// <summary>
    /// <c>ALTER TABLE t { ENABLE | DISABLE } TRIGGER USER</c> (G-259): sets the state of every trigger the project declares on the table, wherever it is declared.
    /// </summary>
    private static void ApplyUserTriggerState(
        AlterTableObjectStateNode state,
        int treeIndex,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree,
        bool warnWhenNone = true)
    {
        var found = false;
        foreach (var nodes in nodesByTree)
        {
            for (var index = 0; index < nodes.Count; index++)
            {
                if (nodes[index] is TriggerNode trigger
                    && string.Equals(trigger.TableName, state.TableName, StringComparison.Ordinal)
                    && string.Equals(trigger.SchemaName, state.SchemaName, StringComparison.Ordinal))
                {
                    nodes[index] = trigger with { EnabledState = state.State };
                    found = true;
                }
            }
        }

        if (!found && warnWhenNone)
        {
            diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                SqlDiagnosticSeverity.Warning,
                $"ALTER TABLE {Describe(state.SchemaName, state.TableName ?? string.Empty)} {state.State} TRIGGER USER: the project declares no trigger on that table, so the action is ignored.",
                DiagnosticSource));
        }
    }

    /// <summary>
    /// <c>ALTER TABLE t { ENABLE | DISABLE } TRIGGER ALL</c> (G-261): the triggers the project declares on the table take the state as with <c>USER</c> (G-259), and the table's internal (foreign-key)
    /// triggers, which the project does not declare, are kept as the table's <c>InternalTriggerState</c>. A table the project does not declare is a warning.
    /// </summary>
    private static void ApplyAllTriggerState(
        AlterTableObjectStateNode state,
        int treeIndex,
        Dictionary<string, (int TreeIndex, int NodeIndex)> tables,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        if (state.TableName is null || !tables.TryGetValue(Key(state.SchemaName, state.TableName), out var location))
        {
            diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                SqlDiagnosticSeverity.Warning,
                $"ALTER TABLE {Describe(state.SchemaName, state.TableName ?? string.Empty)} {state.State} TRIGGER ALL: the project does not declare that table, so the action is ignored.",
                DiagnosticSource));
            return;
        }

        ApplyUserTriggerState(state, treeIndex, nodesByTree, diagnosticsByTree, warnWhenNone: false);
        var table = (TableNode)nodesByTree[location.TreeIndex][location.NodeIndex];
        nodesByTree[location.TreeIndex][location.NodeIndex] = table with { InternalTriggerState = state.State };
    }

    /// <summary>
    /// <c>ALTER TABLE t CLUSTER ON i</c> and <c>REPLICA IDENTITY USING INDEX i</c> (G-255, G-256): marks the index, or the primary key or unique constraint, of that name on the table, wherever in the
    /// project it is declared.
    /// </summary>
    private static void ApplyIndexFlag(
        string? schemaName,
        string? tableName,
        string indexName,
        string action,
        bool replicaIdentity,
        int treeIndex,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        foreach (var nodes in nodesByTree)
        {
            var index = nodes.FindIndex(node =>
                (node is IndexNode candidate && string.Equals(candidate.Name, indexName, StringComparison.Ordinal)
                    && string.Equals(candidate.TableName, tableName, StringComparison.Ordinal) && string.Equals(candidate.SchemaName, schemaName, StringComparison.Ordinal))
                || (node is ConstraintNode constraint && string.Equals(constraint.Name is { Length: > 0 } ? constraint.Name : DefaultKeyName(constraint), indexName, StringComparison.Ordinal)
                    && string.Equals(constraint.TableName, tableName, StringComparison.Ordinal) && string.Equals(constraint.SchemaName, schemaName, StringComparison.Ordinal)));
            if (index < 0)
            {
                continue;
            }

            nodes[index] = nodes[index] switch
            {
                IndexNode found => replicaIdentity ? found with { IsReplicaIdentity = true } : found with { IsClustered = true },
                ConstraintNode found => replicaIdentity ? found with { IsReplicaIdentity = true } : found with { IsClustered = true },
                var other => other,
            };
            return;
        }

        diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
            SqlDiagnosticSeverity.Warning,
            $"ALTER TABLE {Describe(schemaName, tableName ?? string.Empty)} {action} {indexName}: the project does not declare that index, so the action is ignored.",
            DiagnosticSource));
    }

    /// <summary>The name PostgreSQL gives an unnamed key (<c>t_pkey</c>, <c>t_a_key</c>), before any collision suffix, so a flag can name it before names are assigned (G-255, G-256).</summary>
    private static string? DefaultKeyName(ConstraintNode constraint)
        => DefaultConstraintNamer.IsIndexBacked(constraint.ConstraintType) && DefaultConstraintNamer.TryGetNameParts(constraint, out var table, out var addition, out var label)
            ? DefaultConstraintNamer.MakeObjectName(table, addition, label)
            : null;

    /// <summary><c>ALTER TABLE t SET WITHOUT CLUSTER</c> (G-260): the project states that the table is clustered on no index.</summary>
    private static void ApplyWithoutCluster(
        AlterTableClusterOnNode withoutCluster,
        int treeIndex,
        Dictionary<string, (int TreeIndex, int NodeIndex)> tables,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        if (withoutCluster.TableName is null || !tables.TryGetValue(Key(withoutCluster.SchemaName, withoutCluster.TableName), out var location))
        {
            diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                SqlDiagnosticSeverity.Warning,
                $"ALTER TABLE {Describe(withoutCluster.SchemaName, withoutCluster.TableName ?? string.Empty)} SET WITHOUT CLUSTER: the project does not declare that table, so the action is ignored.",
                DiagnosticSource));
            return;
        }

        var table = (TableNode)nodesByTree[location.TreeIndex][location.NodeIndex];
        nodesByTree[location.TreeIndex][location.NodeIndex] = table with { WithoutCluster = true };
    }

    /// <summary>
    /// A table the project both clusters on an index and sets without cluster (G-260): PostgreSQL's answer depends on statement order, which hkmast cannot know across files, so the index wins and the
    /// table gets a warning.
    /// </summary>
    private static void ResolveWithoutClusterConflicts(List<List<SqlNode>> nodesByTree, List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        for (var treeIndex = 0; treeIndex < nodesByTree.Count; treeIndex++)
        {
            var nodes = nodesByTree[treeIndex];
            for (var nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
            {
                if (nodes[nodeIndex] is not TableNode { WithoutCluster: true, Name: { } tableName } table)
                {
                    continue;
                }

                var clustered = nodesByTree.Any(tree => tree.Any(node =>
                    (node is IndexNode { IsClustered: true } index && string.Equals(index.TableName, tableName, StringComparison.Ordinal) && string.Equals(index.SchemaName, table.SchemaName, StringComparison.Ordinal))
                    || (node is ConstraintNode { IsClustered: true } constraint && string.Equals(constraint.TableName, tableName, StringComparison.Ordinal) && string.Equals(constraint.SchemaName, table.SchemaName, StringComparison.Ordinal))));
                if (!clustered)
                {
                    continue;
                }

                nodes[nodeIndex] = table with { WithoutCluster = false };
                diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                    SqlDiagnosticSeverity.Warning,
                    $"ALTER TABLE {Describe(table.SchemaName, tableName)} SET WITHOUT CLUSTER: the project also says CLUSTER ON an index of that table; hkmast cannot know which statement runs last, so CLUSTER ON wins.",
                    DiagnosticSource));
            }
        }
    }

    /// <summary>
    /// <c>ALTER TABLE child ALTER COLUMN c SET|DROP DEFAULT</c> for a column the child only inherits (G-237): the child lists no such column, so the default is kept on the table and applied once it
    /// has its parents' columns. True when it was recorded.
    /// </summary>
    private static bool TryRecordInheritedDefault(
        AlterTableColumnDefaultNode columnDefault,
        string? filePath,
        Dictionary<string, (int TreeIndex, int NodeIndex)> tables,
        List<List<SqlNode>> nodesByTree)
    {
        if (columnDefault.TableName is null || !tables.TryGetValue(Key(columnDefault.SchemaName, columnDefault.TableName), out var location))
        {
            return false;
        }

        var table = (TableNode)nodesByTree[location.TreeIndex][location.NodeIndex];
        if ((table.InheritsFrom.Count == 0 && string.IsNullOrWhiteSpace(table.PartitionOfTableName))
            || table.Columns.Any(column => string.Equals(column.Name, columnDefault.ColumnName, StringComparison.Ordinal)))
        {
            return false;
        }

        nodesByTree[location.TreeIndex][location.NodeIndex] = table with
        {
            InheritedColumnDefaults = [.. table.InheritedColumnDefaults.Where(existing => !string.Equals(existing.ColumnName, columnDefault.ColumnName, StringComparison.Ordinal)),
                new InheritedColumnDefault(columnDefault.ColumnName, columnDefault.RawExpression, columnDefault.ExpressionAst) { Place = PlaceOf(filePath, columnDefault) }],
        };
        return true;
    }

    /// <summary>
    /// <c>ALTER VIEW v ALTER COLUMN c SET|DROP DEFAULT</c>, or <c>ALTER TABLE ONLY v ...</c> as <c>pg_dump</c> writes it, for a view the project declares (G-291): the default is kept on the
    /// view. True when the statement names a view and no table. A later statement for the same column replaces the earlier one; <c>DROP DEFAULT</c> removes it.
    /// </summary>
    private static bool TryApplyViewColumnDefault(
        AlterTableColumnDefaultNode columnDefault,
        Dictionary<string, (int TreeIndex, int NodeIndex)> tables,
        List<List<SqlNode>> nodesByTree)
    {
        if (columnDefault.TableName is null || tables.ContainsKey(Key(columnDefault.SchemaName, columnDefault.TableName)))
        {
            return false;
        }

        for (var treeIndex = 0; treeIndex < nodesByTree.Count; treeIndex++)
        {
            var nodes = nodesByTree[treeIndex];
            for (var nodeIndex = 0; nodeIndex < nodes.Count; nodeIndex++)
            {
                if (nodes[nodeIndex] is not ViewNode { IsMaterialized: false } view
                    || !string.Equals(view.Name, columnDefault.TableName, StringComparison.Ordinal)
                    || !string.Equals(view.SchemaName, columnDefault.SchemaName, StringComparison.Ordinal))
                {
                    continue;
                }

                var defaults = view.ColumnDefaults.Where(existing => !string.Equals(existing.ColumnName, columnDefault.ColumnName, StringComparison.Ordinal)).ToList();
                if (columnDefault.RawExpression is { } expression)
                {
                    defaults.Add(new ViewColumnDefault(columnDefault.ColumnName, expression));
                }

                nodes[nodeIndex] = view with { ColumnDefaults = defaults };
                return true;
            }
        }

        return false;
    }

    private static void ApplyReplicaIdentity(
        AlterTableReplicaIdentityNode replicaIdentity,
        int treeIndex,
        Dictionary<string, (int TreeIndex, int NodeIndex)> tables,
        List<List<SqlNode>> nodesByTree,
        List<List<SqlDiagnostic>> diagnosticsByTree)
    {
        if (replicaIdentity.TableName is null || !tables.TryGetValue(Key(replicaIdentity.SchemaName, replicaIdentity.TableName), out var location))
        {
            diagnosticsByTree[treeIndex].Add(new SqlDiagnostic(
                SqlDiagnosticSeverity.Warning,
                $"ALTER TABLE {Describe(replicaIdentity.SchemaName, replicaIdentity.TableName ?? string.Empty)} REPLICA IDENTITY: the project does not declare that table, so the action is ignored.",
                DiagnosticSource));
            return;
        }

        var table = (TableNode)nodesByTree[location.TreeIndex][location.NodeIndex];
        nodesByTree[location.TreeIndex][location.NodeIndex] = table with { ReplicaIdentity = replicaIdentity.Mode };
        if (replicaIdentity.IndexName is not null)
        {
            ApplyIndexFlag(replicaIdentity.SchemaName, replicaIdentity.TableName, replicaIdentity.IndexName, "REPLICA IDENTITY USING INDEX", replicaIdentity: true, treeIndex, nodesByTree, diagnosticsByTree);
        }
    }
}

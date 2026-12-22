using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy;

/// <summary>
/// One statement of <c>publish --concurrently</c> that runs after the transaction commits, on its own (G-271): <c>CREATE INDEX CONCURRENTLY</c> and the like cannot run
/// in a transaction block. <see cref="CleanupSql"/>, when set, is run if it fails, so a half-built index is not left behind.
/// </summary>
/// <param name="Sql">The statement, with its semicolon.</param>
/// <param name="Description">What it does, for the progress line and a failure (<c>build index s.i concurrently</c>).</param>
/// <param name="CleanupSql">What undoes a failed <paramref name="Sql"/>: <c>DROP INDEX CONCURRENTLY IF EXISTS</c> of the index it was building.</param>
public sealed record AfterCommitStep(string Sql, string Description, string? CleanupSql = null)
{
    /// <summary>
    /// The schema of the <c>CREATE SCHEMA</c> the object this step builds was written in (G-416; <see cref="SqlOperation.SchemaElementOf"/>): the step runs with that schema
    /// first on the search path (<see cref="SchemaElementSession"/>), so a name its text writes without a schema is bound where PostgreSQL would have bound it. Null for an object
    /// written on its own.
    /// </summary>
    public string? SchemaElementOf { get; init; }

    /// <summary>
    /// True when <see cref="CleanupSql"/> drops an index an earlier step finished, not what this one was making (G-452): after a failure that says nothing against the index (a
    /// lock not granted in time, a deadlock, a canceled statement) it is kept, and the next <c>publish --concurrently</c> uses it.
    /// </summary>
    public bool CleanupDropsFinished { get; init; }
}

/// <summary>
/// <c>publish --concurrently</c> (G-271, design approved with corrections on 2026-10-14): the script split into the part that runs in one transaction and the statements
/// that run after it commits, one at a time, so building an index or checking a constraint on a table that already exists does not block its writes for as long as it
/// takes.
/// <list type="bullet">
/// <item>A new index on such a table is built with <c>CREATE INDEX CONCURRENTLY</c>. On a partitioned table, where PostgreSQL refuses that, it is created <c>ON ONLY</c> the
/// parent in the transaction, then built concurrently on each partition and attached to it, partition by partition. One the project itself writes <c>ON ONLY</c> the
/// partitioned table (G-412) builds nothing and stays in the transaction as written.</item>
/// <item>A changed plain index is built concurrently under a temporary name, the old one dropped concurrently, and the new one renamed. One a whole index created in the
/// transaction on a table it is a partition of would adopt (G-422) is dropped in the transaction instead, before that index, and built concurrently after.</item>
/// <item>A new foreign key or <c>CHECK</c> is added <c>NOT VALID</c> in the transaction and validated after it (a foreign key on a partitioned table stays in the
/// transaction before PostgreSQL 18, which is the first to accept <c>NOT VALID</c> for one). One the database already has <c>NOT VALID</c>, such as after a publish that
/// stopped before validating it, is only validated after the commit (G-453).</item>
/// <item>A new unique constraint, and a primary key whose columns are already <c>NOT NULL</c>, are built as a unique index concurrently and then added
/// <c>USING INDEX</c>.</item>
/// <item>What an earlier run that stopped partway had finished is used, not built again (G-452): a changed index under its temporary name, the index of a key not added yet,
/// and the partitions' indexes of a partitioned table's, of which only the missing ones are built.</item>
/// </list>
/// Everything else stays in the transaction: a table the same publish creates is empty, an exclusion constraint has no <c>USING INDEX</c> form, a constraint's own
/// index cannot be dropped concurrently, and anything a foreign key in the transaction relies on must exist before it.
/// </summary>
public sealed record ConcurrentPublishPlan(OperationBatch Transactional, IReadOnlyList<AfterCommitStep> AfterCommit)
{
    /// <summary>The line a printed or written script puts between the two parts.</summary>
    public const string Marker = "-- hkmast --concurrently: the statements below run outside a transaction, one at a time";

    /// <summary>
    /// Splits <paramref name="batch"/>. <paramref name="existingRelations"/> is every relation name the database has in the schemas involved (schema, name), which an index
    /// built on a partition must not take; <paramref name="serverMajorVersion"/> decides whether a foreign key on a partitioned table can be added <c>NOT VALID</c>.
    /// With <paramref name="projectModel"/>, a finished index an earlier run left is used when it is the project's in everything but its name (G-452); without it, none is.
    /// </summary>
    public static ConcurrentPublishPlan Create(
        OperationBatch batch, DatabaseModel liveModel, int serverMajorVersion, IReadOnlySet<(string Schema, string Name)> existingRelations, DatabaseModel? projectModel = null)
    {
        ArgumentNullException.ThrowIfNull(batch);
        ArgumentNullException.ThrowIfNull(liveModel);
        ArgumentNullException.ThrowIfNull(existingRelations);

        var operations = batch.Operations;
        var droppedTables = operations.OfType<DropOperation>().Select(static drop => drop.Node).OfType<TableDefinition>().Select(static table => TableId(table.SchemaName, table.Name))
            .Concat(operations.OfType<DropOperation>().Select(static drop => drop.Node).OfType<ViewDefinition>().Select(static view => TableId(view.SchemaName, view.Name)))
            .ToHashSet();
        // The columns of each table this publish drops or changes the type of: an index on one of them cannot be swapped in after the commit.
        var changedColumns = operations.OfType<AlterOperation>()
            .Where(static alter => alter.Change is { OldNode: TableDefinition, NewNode: TableDefinition })
            .ToDictionary(
                static alter => TableId(((TableDefinition)alter.Change.NewNode).SchemaName, ((TableDefinition)alter.Change.NewNode).Name),
                static alter => ChangedColumns((TableDefinition)alter.Change.OldNode, (TableDefinition)alter.Change.NewNode, alter.RecollatedColumns));
        var newTables = operations.OfType<CreateOperation>().Select(static create => create.Node).OfType<TableDefinition>().ToList();
        var liveTables = liveModel.Tables.Values.ToDictionary(static table => TableId(table.SchemaName, table.Name));
        var liveRelations = liveTables.Keys.Concat(liveModel.Views.Values.Where(static view => view.IsMaterialized).Select(static view => TableId(view.SchemaName, view.Name))).ToHashSet();

        // A table whose rows a foreign key in this publish refers to: its key or unique index must exist before that foreign key is added, so it stays in the transaction.
        var referencedByNewForeignKeys = operations.OfType<CreateOperation>().Select(static create => create.Node).OfType<ConstraintDefinition>()
            .Where(static constraint =>
                // Stryker disable once logical : only a foreign key has a referenced table, and every one has one
                IsType(constraint, "FOREIGN KEY") && constraint.ForeignKeyReferencedTable is not null)
            .Select(static constraint => TableId(
                // Stryker disable once nullcoalescing : the semantic model always resolves a foreign key's referenced schema, from the search path when it is not written
                constraint.ForeignKeyReferencedSchemaName ?? constraint.SchemaName, constraint.ForeignKeyReferencedTable!))
            .ToHashSet();
        var referencedByLiveForeignKeys = liveModel.Constraints.Values
            .Where(static constraint =>
                // Stryker disable once logical : only a foreign key has a referenced table, and every one has one
                IsType(constraint, "FOREIGN KEY") && constraint.ForeignKeyReferencedTable is not null)
            .Select(static constraint => TableId(
                // Stryker disable once nullcoalescing : the semantic model always resolves a foreign key's referenced schema, from the search path when it is not written
                constraint.ForeignKeyReferencedSchemaName ?? constraint.SchemaName, constraint.ForeignKeyReferencedTable!))
            .ToHashSet();

        bool IsExistingTable(string? schema, string? table)
            => table is not null && liveRelations.Contains(TableId(schema, table)) && !droppedTables.Contains(TableId(schema, table));

        var takenNames = new HashSet<(string, string)>(existingRelations);
        var dropsById = operations.OfType<DropOperation>().Where(static drop => drop.Node is IndexDefinition).ToDictionary(static drop => (drop.NodeId, drop.NodeKind));
        var moved = new HashSet<SqlOperation>();
        var replaced = new Dictionary<SqlOperation, SqlOperation>();
        var movedNodes = new HashSet<(string, ChangeNodeKind)>();
        var indexSteps = new List<AfterCommitStep>();
        var validationSteps = new List<AfterCommitStep>();
        var transactionalTail = new List<SqlOperation>();

        // The partitions' indexes the project declares and attaches (G-414), by parent index and partition: the parent's partition steps build none there, and each is
        // built under its own name. Only those this script creates: a parent created here is new or dropped first, and a live one's attached indexes go with it.
        var declaredChildren = operations.OfType<CreateOperation>()
            .Where(static create => create.Node is IndexDefinition { AttachedTo: not null })
            .Select(static create => (IndexDefinition)create.Node)
            .Select(static index => (index.AttachedTo!, TableId(index.SchemaName, index.TableName)))
            .ToHashSet();

        // A new index on a partitioned table made ON ONLY in the transaction, with its partition steps: decided first, since a declared child created before it is built
        // or attached with it.
        var onlyParents = new Dictionary<string, (List<AfterCommitStep> AfterCommit, List<SqlOperation> InTransaction)>(StringComparer.Ordinal);
        foreach (var create in operations.OfType<CreateOperation>())
        {
            if (create.Node is IndexDefinition { CopiedByLike: null, IsOnly: false } parentIndex &&
                // Stryker disable once equality : every index has at least one key element (PostgreSQL's grammar requires one)
                parentIndex.KeyElements.Count > 0 && IsExistingTable(parentIndex.SchemaName, parentIndex.TableName)
                && liveTables.TryGetValue(TableId(parentIndex.SchemaName, parentIndex.TableName), out var partitioned) && partitioned.PartitionStrategy is not null)
            {
                dropsById.TryGetValue((create.NodeId, create.NodeKind), out var parentDrop);
                var parentTable = TableId(parentIndex.SchemaName, parentIndex.TableName);
                if ((parentIndex.IsUnique && referencedByNewForeignKeys.Contains(parentTable)) || (parentDrop?.Node is IndexDefinition { IsUnique: true } && referencedByLiveForeignKeys.Contains(parentTable)))
                {
                    continue;
                }

                if (PartitionSteps(parentIndex, create.NodeId, liveModel, newTables, takenNames, declaredChildren) is { } steps)
                {
                    onlyParents[parentIndex.Key] = steps;
                }
            }
        }

        // The whole indexes on a partitioned table created in the transaction as written (not made ON ONLY): PostgreSQL's CREATE INDEX on one adopts an equivalent index
        // a partition has that is attached to nothing (G-422).
        // One created ON ONLY for having a rival (G-423) adopts nothing either.
        var wholeParentsInTransaction = operations.OfType<CreateOperation>().Where(static create => create.PartitionSites is null).Select(static create => create.Node).OfType<IndexDefinition>()
            .Where(index => index is { CopiedByLike: null, IsOnly: false } && !onlyParents.ContainsKey(index.Key)
                && (liveTables.TryGetValue(TableId(index.SchemaName, index.TableName), out var table) ? table.PartitionStrategy is not null
                    :
                    // Stryker disable once linq,logical,equality : the whole parents are matched against the ancestors of a live table, which are live tables, never new ones
                    newTables.Any(newTable => TableId(newTable.SchemaName, newTable.Name) == TableId(index.SchemaName, index.TableName) && newTable.PartitionStrategy is not null)))
            .ToList();

        // An index the script would drop, since the project does not have it, that is a finished one of the project's under another name (G-452): its drop is taken out. Not one
        // on a column this publish drops or changes.
        DropOperation? Leftover(string? leftSchema, string? leftTable, Func<IndexDefinition, bool> isIt)
            => projectModel is null ? null : dropsById.Values.FirstOrDefault(drop => !moved.Contains(drop) && drop.Node is IndexDefinition { IsValid: true, IsOnly: false, AttachedTo: null, Comment: null } left
                && TableId(left.SchemaName, left.TableName) == TableId(leftSchema, leftTable)
                && !(changedColumns.TryGetValue(TableId(leftSchema, leftTable), out var columns) && UsesAny(left, columns))
                && isIt(left));

        foreach (var (liveParent, parentIndex) in batch.UnfinishedPartitionedIndexes)
        {
            var attachedHere = operations.OfType<AlterOperation>().Select(static alter => alter.Change)
                .Where(change => change is { OldNode: IndexDefinition { AttachedTo: null }, NewNode: IndexDefinition { AttachedTo: { } to } } && SqlIdentifiers.NameComparer.Equals(to, parentIndex.Key))
                .Select(static change => (IndexDefinition)change.NewNode);
            var covered = liveModel.Indexes.Values.Where(index => SqlIdentifiers.NameComparer.Equals(index.AttachedTo, liveParent.Key)).Concat(attachedHere)
                .Select(static index => TableId(index.SchemaName, index.TableName))
                .Concat(declaredChildren.Where(child => SqlIdentifiers.NameComparer.Equals(child.Item1, parentIndex.Key)).Select(static child => child.Item2))
                .ToHashSet();
            var parentId = TableId(parentIndex.SchemaName, parentIndex.TableName);
            var keysChange = changedColumns.TryGetValue(parentId, out var parentColumns) && UsesAny(parentIndex, parentColumns);
            foreach (var partition in PartitionsOf(parentId, liveModel))
            {
                var partitionId = TableId(partition.SchemaName, partition.Name);
                if (covered.Contains(partitionId) || droppedTables.Contains(partitionId))
                {
                    continue;
                }

                var wanted = parentIndex with { SchemaName = partition.SchemaName, TableName = partition.Name };
                var finished =
                    // Stryker disable once conditional : a partition's columns change with its parent's, so Leftover refuses an index on a changed key column too
                    keysChange ? null : Leftover(partition.SchemaName, partition.Name, left => DiffEngine.IsSameIndex(liveModel, projectModel!, left, wanted));
                if (finished is not null)
                {
                    moved.Add(finished);
                }

                indexSteps.AddRange(PartitionIndexSteps(parentIndex, partition, ScriptGenerator.CloneKeys(parentIndex)!, takenNames, (finished?.Node as IndexDefinition)?.Name));
            }
        }

        foreach (var operation in operations)
        {
            // A constraint the database has NOT VALID and the project wants valid (G-453): its scan leaves the transaction, as a new one's does; what else changes about it stays.
            if (operation is AlterOperation { Change: { NewNode: ConstraintDefinition validated } change } alter
                && change.Details.Any(static detail => detail.PropertyName == nameof(ConstraintDefinition.IsNotValid)))
            {
                var remaining = change.Details.Where(static detail => detail.PropertyName != nameof(ConstraintDefinition.IsNotValid)).ToList();
                if (remaining.Count == 0)
                {
                    moved.Add(alter);
                }
                else
                {
                    replaced[alter] = alter with { Change = change with { Details = remaining } };
                }

                validationSteps.Add(ValidateStep(validated));
                // Stryker disable once statement : an AlterOperation is not a CreateOperation, so the check below skips it too
                continue;
            }

            var create = operation as CreateOperation;
            if (create is null)
            {
                continue;
            }

            switch (create.Node)
            {
                // A partition's index the project attaches (G-414): on a leaf the database has, under a parent at the top of its tree, built concurrently after the commit
                // and then attached. One the parent's CREATE INDEX would adopt goes with the parent: built so when that is made ON ONLY, otherwise left where it is.
                // One on a partition this publish creates is attached at the end of the transaction, after its parent made ON ONLY. A sub-partitioned tree stays as written.
                case IndexDefinition { AttachedTo: { } parentKey } child when
                    // Stryker disable once logical : a clone (on a table this publish creates) has no AttachParent and its parent, a live index or another clone, is never made ON ONLY here, so the case would break for it; a LIKE copy is attached to nothing
                    child.CopiedByLike is null && create.CloneOf is null:
                {
                    var adoptedBy = create.AttachParent is null && onlyParents.ContainsKey(parentKey) ? parentKey : null;
                    if (create.AttachParent is null && adoptedBy is null)
                    {
                        break;
                    }

                    // Stryker disable once nullcoalescing : the parent's key splits into the same schema and name as the AttachParent it names
                    var parentSchemaName = create.AttachParent?.SchemaName ?? SqlIdentifiers.SplitKey(parentKey)[0];
                    // Stryker disable once nullcoalescing : the parent's key splits into the same schema and name as the AttachParent it names
                    var parentName = create.AttachParent?.Name ?? SqlIdentifiers.SplitKey(parentKey)[^1];
                    var attach = CommentSqlHelper.GenerateAttachPartitionIndex(parentSchemaName, parentName, child.SchemaName, child.Name);
                    var parentTableId = create.AttachParent is { } attachParent ? TableId(attachParent.SchemaName, attachParent.TableName) : TableId(SqlIdentifiers.SplitKey(parentKey)[0], null);
                    var parentIsTop = create.AttachParent is null || !(liveTables.TryGetValue(parentTableId, out var parentTable) && parentTable.PartitionOfTableName is not null);
                    var onLeaf = IsExistingTable(child.SchemaName, child.TableName) && liveTables.TryGetValue(TableId(child.SchemaName, child.TableName), out var childTable) && childTable.PartitionStrategy is null;
                    if (onLeaf && parentIsTop && !dropsById.ContainsKey((create.NodeId, create.NodeKind)) &&
                        // Stryker disable once equality : every index has at least one key element (PostgreSQL's grammar requires one)
                        child.KeyElements.Count > 0)
                    {
                        moved.Add(create);
                        // Stryker disable once statement : no statement follows an index create (its comment and cluster are steps of their own), so the set is not read for it
                        movedNodes.Add((create.NodeId, create.NodeKind));
                        indexSteps.AddRange(NewIndexSteps(child, attach, parentName));
                    }
                    else if (adoptedBy is not null)
                    {
                        replaced[create] = create with { AttachParent = null };
                        transactionalTail.Add(new PreservedStatementOperation { NodeId = create.NodeId, NodeKind = create.NodeKind, Statement = attach });
                    }

                    break;
                }

                case IndexDefinition index when index.CopiedByLike is null &&
                    // Stryker disable once equality : every index has at least one key element (PostgreSQL's grammar requires one)
                    index.KeyElements.Count > 0 && IsExistingTable(index.SchemaName, index.TableName):
                {
                    dropsById.TryGetValue((create.NodeId, create.NodeKind), out var drop);
                    var table = TableId(index.SchemaName, index.TableName);
                    // A unique index a foreign key may rely on: one being added in the transaction needs it first, and an existing one cannot lose it for a moment.
                    if ((index.IsUnique && referencedByNewForeignKeys.Contains(table)) || (drop?.Node is IndexDefinition { IsUnique: true } && referencedByLiveForeignKeys.Contains(table)))
                    {
                        break;
                    }

                    if (liveTables.TryGetValue(table, out var liveTable) && liveTable.PartitionStrategy is not null)
                    {
                        // An index the project creates ON ONLY the partitioned table (G-412) builds nothing, and PostgreSQL refuses CONCURRENTLY for it: it stays in the
                        // transaction as written, and no partition gets an index.
                        if (index.IsOnly)
                        {
                            break;
                        }

                        // A changed index on a partitioned table is dropped in the transaction (its partitions' indexes go with it) and made again as a new one.
                        if (!onlyParents.TryGetValue(index.Key, out var partitionSteps))
                        {
                            break;
                        }

                        // Its partition steps build what a parent with a rival (G-423) would give its partitions in the transaction.
                        replaced[create] = create with { OnlyParent = true, PartitionSites = null };
                        indexSteps.AddRange(InElement(partitionSteps.AfterCommit, create.SchemaElementOf));
                        transactionalTail.AddRange(partitionSteps.InTransaction.Select(operation =>
                            // Stryker disable once conditional : the partition steps carry no schema element, so setting a null one gives an equal record
                            create.SchemaElementOf is null ? operation : operation with { SchemaElementOf = create.SchemaElementOf }));
                        break;
                    }

                    // Its new version, finished by an earlier run that stopped before the swap was done (G-452).
                    var built = Leftover(index.SchemaName, index.TableName, left => string.Equals(left.Name, TemporaryName(index.Name), StringComparison.Ordinal)
                        && DiffEngine.IsSameIndex(liveModel, projectModel!, left, index));
                    if (drop is null)
                    {
                        moved.Add(create);
                        // Stryker disable once statement : no statement follows an index create (its comment and cluster are steps of their own), so the set is not read for it
                        movedNodes.Add((create.NodeId, create.NodeKind));
                        if (built is not null)
                        {
                            moved.Add(built);
                            indexSteps.AddRange(InElement(ChangedIndexSteps(null, index, isBuilt: true), create.SchemaElementOf));
                            break;
                        }

                        indexSteps.AddRange(InElement(NewIndexSteps(index), create.SchemaElementOf));
                        break;
                    }

                    // A changed index is replaced without a moment with neither: built under a temporary name, the old one dropped, the new one renamed. Not when the table
                    // changes too (a column the old index uses may be changing), and not for the index the table replicates by.
                    var oldIndex = (IndexDefinition)drop.Node;
                    if ((changedColumns.TryGetValue(table, out var changed) && UsesAny(oldIndex, changed)) || oldIndex.IsReplicaIdentity)
                    {
                        break;
                    }

                    // One a whole index created in the transaction on a table it is a partition of would adopt (G-422): the old one must be gone before that index is
                    // created, so its drop stays in the transaction and only the new one is built after the commit.
                    if (
                        // Stryker disable once logical : an attached index is dropped with its parent, never by a drop of its own, and an index the project attaches is handled by the case above, so both are null here
                        oldIndex.AttachedTo is null && index.AttachedTo is null && AdoptedInTransaction(index, liveTables, wholeParentsInTransaction))
                    {
                        moved.Add(create);
                        // Stryker disable once statement : no statement follows an index create (its comment and cluster are steps of their own), so the set is not read for it
                        movedNodes.Add((create.NodeId, create.NodeKind));
                        indexSteps.AddRange(InElement(NewIndexSteps(index), create.SchemaElementOf));
                        break;
                    }

                    moved.Add(create);
                    moved.Add(drop);
                    // Stryker disable once statement : no statement follows an index create (its comment and cluster are steps of their own), so the set is not read for it
                    movedNodes.Add((create.NodeId, create.NodeKind));
                    if (built is not null)
                    {
                        moved.Add(built);
                    }

                    indexSteps.AddRange(InElement(ChangedIndexSteps(oldIndex, index, isBuilt: built is not null), create.SchemaElementOf));
                    break;
                }

                case ConstraintDefinition constraint when constraint.CopiedByLike is null && IsExistingTable(constraint.SchemaName, constraint.TableName):
                {
                    var table = TableId(constraint.SchemaName, constraint.TableName);
                    var isPartitioned = liveTables.TryGetValue(table, out var liveTable) && liveTable.PartitionStrategy is not null;
                    if ((IsType(constraint, "FOREIGN KEY") || IsType(constraint, "CHECK")) && constraint.IsEnforced && !constraint.IsNotValid)
                    {
                        if (IsType(constraint, "FOREIGN KEY") && isPartitioned && serverMajorVersion < 18)
                        {
                            break;
                        }

                        replaced[create] = create with { Node = constraint with { IsNotValid = true } };
                        validationSteps.Add(ValidateStep(constraint));
                        break;
                    }

                    if (IsKeyBuiltConcurrently(constraint, liveTable, isPartitioned, referencedByNewForeignKeys.Contains(table), dropsByConstraint: operations.OfType<DropOperation>().Any(drop => drop.NodeId == create.NodeId && drop.NodeKind == create.NodeKind)))
                    {
                        moved.Add(create);
                        movedNodes.Add((create.NodeId, create.NodeKind));
                        var keyIndex = Leftover(constraint.SchemaName, constraint.TableName, left => IsIndexOf(left, constraint));
                        if (keyIndex is not null)
                        {
                            moved.Add(keyIndex);
                        }

                        indexSteps.AddRange(KeySteps(constraint, isBuilt: keyIndex is not null));
                    }

                    break;
                }
            }
        }

        if (moved.Count == 0 && replaced.Count == 0 && indexSteps.Count == 0)
        {
            return new ConcurrentPublishPlan(batch, []);
        }

        // A statement that follows a moved object (the comment set on a new constraint) goes with it.
        var followers = operations.OfType<PreservedStatementOperation>().Where(operation => movedNodes.Contains((operation.NodeId, operation.NodeKind))).ToList();
        var followerSteps = followers.Select(static operation => new AfterCommitStep(operation.GenerateSql(), $"run {FirstLine(operation.GenerateSql())}"));

        var transactional = batch with
        {
            Operations =
            [
                .. operations.Where(operation => !moved.Contains(operation) && !followers.Contains(operation)).Select(operation => replaced.TryGetValue(operation, out var replacement) ? replacement : operation),
                .. transactionalTail,
            ],
        };
        return new ConcurrentPublishPlan(transactional, [.. indexSteps, .. followerSteps, .. validationSteps]);
    }

    /// <summary>
    /// The statements after the commit as a script: each on its own, with its semicolon, under <see cref="Marker"/>; empty when there are none. A run of statements for
    /// objects written inside <c>CREATE SCHEMA s</c> (G-416) is wrapped in <c>SET search_path TO s, ...</c> and the session's path put back, as the transaction's script
    /// does; <paramref name="sessionSearchPath"/> is the path the session has by then (the project's <c>searchPath</c>, or a tenant's), null when none is set.
    /// </summary>
    public string AfterCommitScript(IReadOnlyList<string>? sessionSearchPath = null)
    {
        if (AfterCommit.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        string? elementSchema = null;
        foreach (var step in AfterCommit)
        {
            if (!string.Equals(step.SchemaElementOf, elementSchema, StringComparison.Ordinal))
            {
                if (elementSchema is not null)
                {
                    parts.Add(SchemaElementSession.LeaveStatement(sessionSearchPath));
                }

                if (step.SchemaElementOf is { } schema)
                {
                    parts.Add(SchemaElementSession.EnterScript(schema, sessionSearchPath));
                }

                elementSchema = step.SchemaElementOf;
            }

            parts.Add(step.Sql);
        }

        if (elementSchema is not null)
        {
            parts.Add(SchemaElementSession.LeaveStatement(sessionSearchPath));
        }

        return Marker + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, parts);
    }

    /// <summary>The steps marked as built for an object written in <c>CREATE SCHEMA <paramref name="schema"/></c>; unchanged when it is null.</summary>
    private static IEnumerable<AfterCommitStep> InElement(IEnumerable<AfterCommitStep> steps, string? schema)
        =>
            // Stryker disable once conditional : a step carries no schema element until here, so setting a null one gives equal records
            schema is null ? steps : steps.Select(step => step with { SchemaElementOf = schema });

    private static IEnumerable<AfterCommitStep> NewIndexSteps(IndexDefinition index, string? attach = null, string? parentName = null)
    {
        yield return new AfterCommitStep(
            CreateOperation.CreateIndexStatement(index, concurrently: true),
            $"build index {Display(index.SchemaName, index.Name)} concurrently",
            DropIndexConcurrently(index.SchemaName, index.Name));
        if (attach is not null)
        {
            yield return new AfterCommitStep(attach, $"attach {Display(index.SchemaName, index.Name)} to {Display(index.SchemaName,
                // Stryker disable once string : a parent's name is always given with the attach statement
                parentName ?? string.Empty)}");
        }

        foreach (var step in IndexFollowUps(index, index.Name))
        {
            yield return step;
        }
    }

    /// <summary>
    /// The swap of a changed index. <paramref name="isBuilt"/> when an earlier run finished the new one under its temporary name (G-452), and <paramref name="oldIndex"/> null
    /// when it had dropped the old one too: only what is left is done.
    /// </summary>
    private static IEnumerable<AfterCommitStep> ChangedIndexSteps(IndexDefinition? oldIndex, IndexDefinition index, bool isBuilt = false)
    {
        var temporaryName = TemporaryName(index.Name);
        if (!isBuilt)
        {
            yield return new AfterCommitStep(
                CreateOperation.CreateIndexStatement(index, name: temporaryName, concurrently: true),
                $"build the new {Display(index.SchemaName, index.Name)} concurrently, as {temporaryName}",
                DropIndexConcurrently(index.SchemaName, temporaryName));
        }

        if (oldIndex is not null)
        {
            yield return new AfterCommitStep(
                $"DROP INDEX CONCURRENTLY {Qualify(oldIndex.SchemaName, oldIndex.Name)};",
                $"drop the old {Display(oldIndex.SchemaName, oldIndex.Name)} concurrently",
                DropIndexConcurrently(index.SchemaName, temporaryName)) { CleanupDropsFinished = true };
        }

        yield return new AfterCommitStep(
            $"ALTER INDEX {Qualify(index.SchemaName, temporaryName)} RENAME TO {Quote(index.Name)};",
            $"rename {temporaryName} to {index.Name}");
        foreach (var step in IndexFollowUps(index, index.Name))
        {
            yield return step;
        }
    }

    /// <summary>
    /// The partitions' indexes of a new index on a partitioned table: on each partition the database has, built concurrently under the name PostgreSQL gives a clone and
    /// attached at once, so a failure leaves only attached indexes (dropped with the parent's) and none of its own. A partition this publish creates is empty: its index is
    /// made and attached at the end of the transaction (<c>IF NOT EXISTS</c>, since a partition created after the parent's index already has its clone). Null when it cannot
    /// be done so: a partition is itself partitioned, or an expression key cannot be named without its parsed tree.
    /// </summary>
    private static (List<AfterCommitStep> AfterCommit, List<SqlOperation> InTransaction)? PartitionSteps(
        IndexDefinition index, string nodeId, DatabaseModel liveModel, IReadOnlyList<TableDefinition> newTables, HashSet<(string, string)> takenNames,
        IReadOnlySet<(string Parent, (string, string) Table)> declaredChildren)
    {
        if (ScriptGenerator.CloneKeys(index) is not { } keyElements)
        {
            return null;
        }

        var parent = TableId(index.SchemaName, index.TableName);
        var partitions = PartitionsOf(parent, liveModel);
        var newPartitions = newTables
            .Where(table => table.PartitionOfTableName is not null && TableId(
                // Stryker disable once nullcoalescing : the semantic model always resolves the parent's schema, from the search path when it is not written
                table.PartitionOfSchemaName ?? table.SchemaName, table.PartitionOfTableName) == parent)
            .ToList();
        if (partitions.Concat(newPartitions).Any(static partition => partition.PartitionStrategy is not null))
        {
            return null;
        }

        // A partition the project gives an index of its own, attached to this one, gets no other (G-414): the declared one is built under its own name.
        partitions.RemoveAll(partition => declaredChildren.Contains((index.Key, TableId(partition.SchemaName, partition.Name))));
        newPartitions.RemoveAll(partition => declaredChildren.Contains((index.Key, TableId(partition.SchemaName, partition.Name))));

        var inTransaction = new List<SqlOperation>();
        foreach (var partition in newPartitions)
        {
            // Stryker disable once string : the semantic model always gives a table its schema
            var schema = partition.SchemaName ?? "public";
            var name = GeneratedIndexNames.Choose(partition.Name, keyElements, index.IncludeColumns, candidate => takenNames.Contains((schema, candidate)));
            takenNames.Add((schema, name));
            var partitionIndex = index with { SchemaName = partition.SchemaName, TableName = partition.Name };
            var create = WithIfNotExists(CreateOperation.CreateIndexStatement(partitionIndex, name: name));
            inTransaction.Add(new PreservedStatementOperation { NodeId = nodeId, NodeKind = ChangeNodeKind.Index, Statement = create });
            inTransaction.Add(new PreservedStatementOperation
            {
                NodeId = nodeId,
                NodeKind = ChangeNodeKind.Index,
                Statement = $"ALTER INDEX {Qualify(index.SchemaName, index.Name)} ATTACH PARTITION {Qualify(partition.SchemaName, name)};",
            });
        }

        var steps = new List<AfterCommitStep>();
        foreach (var partition in partitions)
        {
            steps.AddRange(PartitionIndexSteps(index, partition, keyElements, takenNames, finished: null));
        }

        return (steps, inTransaction);
    }

    /// <summary>
    /// A partitioned table's index on one partition: built concurrently under the name PostgreSQL gives a clone, and attached; or only attached, when an earlier run finished it
    /// as <paramref name="finished"/> (G-452).
    /// </summary>
    private static IEnumerable<AfterCommitStep> PartitionIndexSteps(
        IndexDefinition index, TableDefinition partition, IReadOnlyList<IndexKeyElementNode> keyElements, HashSet<(string, string)> takenNames, string? finished)
    {
        var name = finished;
        if (name is null)
        {
            // Stryker disable once string : the semantic model always gives a table its schema
            var schema = partition.SchemaName ?? "public";
            name = GeneratedIndexNames.Choose(partition.Name, keyElements, index.IncludeColumns, candidate => takenNames.Contains((schema, candidate)));
            takenNames.Add((schema, name));
            yield return new AfterCommitStep(
                CreateOperation.CreateIndexStatement(index with { SchemaName = partition.SchemaName, TableName = partition.Name }, name: name, concurrently: true),
                $"build index {Display(partition.SchemaName, name)} on partition {Display(partition.SchemaName, partition.Name)} concurrently",
                DropIndexConcurrently(partition.SchemaName, name));
        }

        yield return new AfterCommitStep(
            $"ALTER INDEX {Qualify(index.SchemaName, index.Name)} ATTACH PARTITION {Qualify(partition.SchemaName, name)};",
            $"attach {Display(partition.SchemaName, name)} to {Display(index.SchemaName, index.Name)}");
    }

    private static List<TableDefinition> PartitionsOf((string, string) parent, DatabaseModel model)
        => model.Tables.Values
            .Where(table => table.PartitionOfTableName is not null && TableId(
                // Stryker disable once nullcoalescing : the semantic model always resolves the parent's schema, from the search path when it is not written
                table.PartitionOfSchemaName ?? table.SchemaName, table.PartitionOfTableName) == parent)
            .OrderBy(static table => table.SchemaName, StringComparer.Ordinal)
            .ThenBy(static table => table.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The <c>CREATE [UNIQUE] INDEX</c> statement with <c>IF NOT EXISTS</c> after its first words, and only there (G-380: a string in the index's predicate
    /// may hold the same words).
    /// </summary>
    private static string WithIfNotExists(string statement)
    {
        foreach (var head in (string[])["CREATE UNIQUE INDEX ", "CREATE INDEX "])
        {
            if (statement.StartsWith(head, StringComparison.Ordinal))
            {
                return head + "IF NOT EXISTS " + statement[head.Length..];
            }
        }

        return statement;
    }

    /// <summary>
    /// True when one of <paramref name="wholeParents"/> is on a table <paramref name="index"/>'s table is a partition of, at any depth, and equivalent to it: its
    /// <c>CREATE INDEX</c> would adopt <paramref name="index"/>'s old self as its own index on the partition (G-422).
    /// </summary>
    private static bool AdoptedInTransaction(IndexDefinition index, IReadOnlyDictionary<(string, string), TableDefinition> liveTables, IReadOnlyList<IndexDefinition> wholeParents)
    {
        if (wholeParents.Count == 0)
        {
            return false;
        }

        var ancestors = new HashSet<(string, string)>();
        for (var tableId = TableId(index.SchemaName, index.TableName);
            liveTables.TryGetValue(tableId, out var table) && table.PartitionOfTableName is { } parentName
                && ancestors.Add(TableId(
                    // Stryker disable once nullcoalescing : the semantic model always resolves the parent's schema, from the search path when it is not written
                    table.PartitionOfSchemaName ?? table.SchemaName, parentName));)
        {
            tableId = TableId(
                // Stryker disable once nullcoalescing : the semantic model always resolves the parent's schema, from the search path when it is not written
                table.PartitionOfSchemaName ?? table.SchemaName, parentName);
        }

        return wholeParents.Any(parent => ancestors.Contains(TableId(parent.SchemaName, parent.TableName)) && PartitionIndexEquivalence.AreEquivalent(parent, index));
    }

    /// <summary>The columns of a table that a change drops or gives another type or collation (G-356).</summary>
    private static HashSet<string> ChangedColumns(TableDefinition oldTable, TableDefinition newTable, IReadOnlySet<string> recollatedColumns)
    {
        var newColumns = newTable.Columns.ToDictionary(static column => column.Name, StringComparer.Ordinal);
        return oldTable.Columns
            .Where(column => !newColumns.TryGetValue(column.Name, out var newColumn)
                || recollatedColumns.Contains(column.Name)
                || !string.Equals(column.GetComparableTypeSignature(), newColumn.GetComparableTypeSignature(), StringComparison.Ordinal))
            .Select(static column => column.Name)
            .ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>True when <paramref name="index"/> may use one of <paramref name="columns"/>: it names one, or it has an expression or a predicate, which could.</summary>
    private static bool UsesAny(IndexDefinition index, HashSet<string> columns)
        => columns.Count > 0
            && (index.KeyElements.Any(static element => element.Name is null)
                || !string.IsNullOrWhiteSpace(index.RawPredicateExpression)
                || index.KeyElements.Select(static element => element.Name!).Concat(index.KeyColumns).Concat(index.IncludeColumns).Any(columns.Contains));

    private static bool IsKeyBuiltConcurrently(ConstraintDefinition constraint, TableDefinition? liveTable, bool isPartitioned, bool referencedByNewForeignKey, bool dropsByConstraint)
    {
        if (isPartitioned || referencedByNewForeignKey || dropsByConstraint || constraint.WithoutOverlaps || liveTable is null)
        {
            return false;
        }

        if (IsType(constraint, "UNIQUE"))
        {
            return constraint.UniqueColumns.Count > 0;
        }

        // USING INDEX makes a primary key's columns NOT NULL, which scans the table under ACCESS EXCLUSIVE; only columns that already are NOT NULL avoid it.
        return IsType(constraint, "PRIMARY KEY")
            && constraint.PrimaryKeyColumns.Count > 0
            && constraint.PrimaryKeyColumns.All(column => liveTable.Columns.Any(live => string.Equals(live.Name, column, StringComparison.Ordinal) && !live.AllowsNull));
    }

    private static AfterCommitStep ValidateStep(ConstraintDefinition constraint)
        => new(
            $"ALTER TABLE {Qualify(constraint.SchemaName, constraint.TableName!)} VALIDATE CONSTRAINT {Quote(constraint.Name)};",
            $"validate constraint {constraint.Name} on {Display(constraint.SchemaName, constraint.TableName!)}");

    /// <summary>
    /// Whether a live index is the one <see cref="KeySteps"/> builds for <paramref name="constraint"/> (G-452): its name, its columns in order with nothing else said about them
    /// (<c>ADD CONSTRAINT ... USING INDEX</c> takes only the default order, class and collation), and its <c>INCLUDE</c>, <c>NULLS NOT DISTINCT</c> and storage parameters.
    /// </summary>
    private static bool IsIndexOf(IndexDefinition index, ConstraintDefinition constraint)
    {
        var columns = IsType(constraint, "PRIMARY KEY") ? constraint.PrimaryKeyColumns : constraint.UniqueColumns;
        static IEnumerable<string> Options(IReadOnlyList<TableStorageOptionNode> options) =>
            // Stryker disable once linq : both sides are put in the same order, and only their equality is read
            options.Select(static option => option.UnquotedComparisonText).Order(StringComparer.Ordinal);
        return string.Equals(index.Name, constraint.Name, StringComparison.Ordinal)
            && index.IsUnique
            && index.NullsNotDistinct == constraint.NullsNotDistinct
            && (
                // Stryker disable once string : a unique index is always a B-tree in PostgreSQL, so only "btree" or no method written reaches here
                string.IsNullOrWhiteSpace(index.AccessMethod) || string.Equals(index.AccessMethod.Trim(), "btree", StringComparison.OrdinalIgnoreCase))
            && string.IsNullOrWhiteSpace(index.RawPredicateExpression)
            && index.KeyElements.All(static key => key is { Name: not null, CollationName: null, OperatorClassName: null, IsDescending: false } && key.NullsFirst != true && key.OperatorClassOptions.Count == 0)
            && index.KeyElements.Select(static key => key.Name!).SequenceEqual(columns, StringComparer.Ordinal)
            && index.IncludeColumns.SequenceEqual(constraint.IncludeColumns, StringComparer.Ordinal)
            && Options(index.StorageOptions).SequenceEqual(Options(constraint.IndexStorageOptions), StringComparer.Ordinal);
    }

    private static IEnumerable<AfterCommitStep> KeySteps(ConstraintDefinition constraint, bool isBuilt = false)
    {
        var table = constraint.TableName!;
        var isPrimaryKey = IsType(constraint, "PRIMARY KEY");
        var columns = isPrimaryKey ? constraint.PrimaryKeyColumns : constraint.UniqueColumns;
        var include = CreateOperation.BuildIncludeClause(constraint.IncludeColumns);
        var nulls = constraint.NullsNotDistinct ? " NULLS NOT DISTINCT" : string.Empty;
        if (!isBuilt)
        {
            yield return new AfterCommitStep(
                $"CREATE UNIQUE INDEX CONCURRENTLY {Quote(constraint.Name)} ON {Qualify(constraint.SchemaName, table)} ({string.Join(", ", columns.Select(Quote))}){include}{nulls}{CreateOperation.BuildIndexStorageClause(constraint.IndexStorageOptions)};",
                $"build the index of {(isPrimaryKey ? "primary key" : "unique constraint")} {constraint.Name} on {Display(constraint.SchemaName, table)} concurrently",
                DropIndexConcurrently(constraint.SchemaName, constraint.Name));
        }

        var deferrable = constraint.IsDeferrable ? (constraint.IsInitiallyDeferred == true ? " DEFERRABLE INITIALLY DEFERRED" : " DEFERRABLE INITIALLY IMMEDIATE") : string.Empty;
        yield return new AfterCommitStep(
            $"ALTER TABLE {Qualify(constraint.SchemaName, table)} ADD CONSTRAINT {Quote(constraint.Name)} {(isPrimaryKey ? "PRIMARY KEY" : "UNIQUE")} USING INDEX {Quote(constraint.Name)}{deferrable};",
            $"add {(isPrimaryKey ? "primary key" : "unique constraint")} {constraint.Name} using its index",
            DropIndexConcurrently(constraint.SchemaName, constraint.Name)) { CleanupDropsFinished = true };
        foreach (var flag in Flags(constraint.SchemaName, table, constraint.Name, constraint.IsClustered, constraint.IsReplicaIdentity))
        {
            yield return flag;
        }
    }

    private static IEnumerable<AfterCommitStep> IndexFollowUps(IndexDefinition index, string name)
    {
        if (CommentSqlHelper.GenerateIndexComment(index.SchemaName, name, index.Comment) is { } comment)
        {
            yield return new AfterCommitStep(comment, $"comment on index {Display(index.SchemaName, name)}");
        }

        foreach (var flag in Flags(index.SchemaName, index.TableName!, name, index.IsClustered, index.IsReplicaIdentity))
        {
            yield return flag;
        }
    }

    private static IEnumerable<AfterCommitStep> Flags(string? schema, string table, string index, bool isClustered, bool isReplicaIdentity)
    {
        if (isClustered)
        {
            yield return new AfterCommitStep(CommentSqlHelper.GenerateClusterOn(schema, table, index), $"cluster {Display(schema, table)} on {index}");
        }

        if (isReplicaIdentity)
        {
            yield return new AfterCommitStep(CommentSqlHelper.GenerateReplicaIdentityUsingIndex(schema, table, index), $"set the replica identity of {Display(schema, table)} to {index}");
        }
    }

    /// <summary>The name a changed index is built under before the old one is dropped: its own name, clipped to fit 63 bytes, and <c>_hkmast_new</c>.</summary>
    public static string TemporaryName(string name)
    {
        const string Suffix = "_hkmast_new";
        var limit = 63 - Suffix.Length;
        return Hkmast.Parser.TextClipping.TruncateToUtf8Bytes(name, limit) + Suffix;
    }

    private static string DropIndexConcurrently(string? schema, string name) => $"DROP INDEX CONCURRENTLY IF EXISTS {Qualify(schema, name)};";

    private static bool IsType(ConstraintDefinition constraint, string type)
        => string.Equals(constraint.ConstraintType?.Trim(), type, StringComparison.OrdinalIgnoreCase);

    private static (string, string) TableId(string? schema, string? name) =>
        // Stryker disable once string : the semantic model always gives an object its schema, and a null name comes only where the id is not read (and no table has an empty name)
        (schema ?? "public", name ?? string.Empty);

    private static string FirstLine(string sql)
    {
        var line = sql.Split('\n')[0].Trim();
        return Hkmast.Parser.TextClipping.Shorten(line, 80);
    }

    private static string Display(string? schema, string name) =>
        // Stryker disable once string : the semantic model always gives an object its schema
        $"{schema ?? "public"}.{name}";

    private static string Qualify(string? schema, string name) =>
        // Stryker disable once conditional : the semantic model always gives an object its schema
        schema is null ? Quote(name) : $"{Quote(schema)}.{Quote(name)}";

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}

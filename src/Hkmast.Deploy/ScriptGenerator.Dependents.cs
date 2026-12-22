using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Semantics;

namespace Hkmast.Deploy;

/// <summary>
/// Dropping and recreating the objects in the way of a change PostgreSQL refuses while they exist (G-103). PostgreSQL won't change a
/// column's type, or drop the column, while a view uses it (<c>0A000</c>, <c>2BP01</c>). The views that use a column this publish changes,
/// and the views built on those, are dropped before the change (dependent first) and created again after it from the project, with their
/// grants and owner (G-116); a comment in the script says why. A dependent the project doesn't have (another project's view in the same
/// database) can't be recreated from the project, so the publish is refused and names it, rather than failing on the server.
/// </summary>
public sealed partial class ScriptGenerator
{
    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private static string QuoteQualified(string? schemaName, string name)
        => string.IsNullOrWhiteSpace(schemaName) ? Quote(name) : $"{Quote(schemaName)}.{Quote(name)}";

    private sealed record DependentRebuilds(IReadOnlyDictionary<string, string> Reasons, IReadOnlyDictionary<string, string> Kinds)
    {
        public static DependentRebuilds None { get; } = new(new Dictionary<string, string>(), new Dictionary<string, string>());
    }

    /// <summary>
    /// The live objects in the way of this publish, each with why: those that use a column a table alter drops or retypes (G-103), and
    /// those that use a routine it drops and recreates (G-105); then, transitively, whatever uses one of those (a view on such a view, a
    /// routine calling such a routine), since PostgreSQL won't drop an object another one uses.
    /// </summary>
    private static DependentRebuilds FindDependentRebuilds(
        IEnumerable<ModifiedChange> modifiedChanges,
        IReadOnlySet<string> droppedRoutines,
        DependencyGraph graph,
        IReadOnlyDictionary<string, IReadOnlySet<string>> recollatedColumns,
        IEnumerable<KeyValuePair<string, IReadOnlySet<string>>>? swappedColumns = null,
        IReadOnlySet<string>? replacedRelations = null)
    {
        replacedRelations ??= new HashSet<string>();
        // The columns an enum type's swap moves (G-191) are retyped as surely as a table alter's, and what uses them is in the way the same.
        var swapped = swappedColumns?.ToArray() ?? [];
        // A view whose output columns change in a way CREATE OR REPLACE VIEW can't make is itself dropped and recreated (G-104); one whose columns are
        // only renamed, with columns perhaps added after them, is renamed and replaced in place (G-276).
        var reshapedViews = modifiedChanges
            .Where(static change => change.OldNode is ViewDefinition { IsMaterialized: false } oldView && change.NewNode is ViewDefinition { IsMaterialized: false } newView
                && !IsAppendOnly(oldView.ServerOutputColumns, newView.ServerOutputColumns))
            .Select(static change => change.NodeId)
            .ToArray();
        if (graph.ReplacedDependencies.Count == 0 && reshapedViews.Length == 0)
        {
            return DependentRebuilds.None;
        }

        var changedColumns = new Dictionary<string, IReadOnlySet<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var (table, columns) in swapped)
        {
            changedColumns[table] = changedColumns.TryGetValue(table, out var already)
                ? already.Concat(columns).ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer)
                : columns;
        }
        // The columns each table's alter drops or drops and adds again (a changed generated expression): a generated column among them is out of the way.
        var removedColumns = new Dictionary<string, IReadOnlySet<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var modified in modifiedChanges)
        {
            if (modified.OldNode is TableDefinition oldTable && modified.NewNode is TableDefinition newTable
                && ColumnsChangedUnderDependents(oldTable, newTable, ColumnCollationChanges.Of(recollatedColumns, newTable)) is { Count: > 0 } columns)
            {
                changedColumns[modified.NodeId] = changedColumns.TryGetValue(modified.NodeId, out var swappedHere)
                    ? swappedHere.Concat(columns).ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer)
                    : columns;
                removedColumns[modified.NodeId] = ColumnsNoLongerInTheWay(oldTable, newTable);
            }
        }

        if (changedColumns.Count == 0 && droppedRoutines.Count == 0 && reshapedViews.Length == 0 && replacedRelations.Count == 0)
        {
            return DependentRebuilds.None;
        }

        var reasons = new Dictionary<string, string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var kinds = new Dictionary<string, string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var pending = new Queue<(string Key, string Kind)>();
        void Add(LiveDependency dependency, string reason)
        {
            if (droppedRoutines.Contains(dependency.DependentKey) || !reasons.TryAdd(dependency.DependentKey, reason))
            {
                return;
            }

            kinds[dependency.DependentKey] = dependency.DependentKind;
            pending.Enqueue((dependency.DependentKey, dependency.DependentKind));
        }

        foreach (var view in reshapedViews)
        {
            reasons[view] = "its output columns change in a way CREATE OR REPLACE VIEW can't make (one is removed, reordered, renamed, or retyped)";
            // Stryker disable once string : a reshaped view is a modified change, so the kind is read only to tell a materialized view, which this is not
            kinds[view] = "view";
            pending.Enqueue((view, "view"));
        }

        foreach (var dependency in graph.ReplacedDependencies)
        {
            // A table or view the project makes again as another kind is dropped (G-463).
            if (dependency.ReferencedKind == "relation" && replacedRelations.Contains(dependency.ReferencedKey))
            {
                Add(dependency, $"it uses {dependency.ReferencedKey}, which is dropped and made again as another kind of object");
                continue;
            }

            if (dependency.ReferencedKind is "routine" or "operator")
            {
                if (droppedRoutines.Contains(dependency.ReferencedKey))
                {
                    Add(dependency, dependency.ReferencedKind == "operator"
                        ? $"it uses the operator {dependency.ReferencedKey}, which this publish drops and creates again (an operator cannot be altered), and PostgreSQL won't drop it while the {dependency.DependentKind} exists"
                        : $"it uses {dependency.ReferencedKey}, which this publish drops and creates again (a change CREATE OR REPLACE can't make), and PostgreSQL won't drop it while the {dependency.DependentKind} exists");
                }

                // Stryker disable once statement : a routine's or operator's key is never a table's, so the column lookup below finds nothing for it
                continue;
            }

            if (changedColumns.TryGetValue(dependency.ReferencedKey, out var columns)
                && (dependency.ReferencedColumn is null || columns.Contains(dependency.ReferencedColumn)))
            {
                // A generated column the same alter drops, regenerates or makes ordinary (G-430) is out of the way already. One it only retypes is not (G-401): it
                // is still there when its column changes, and PostgreSQL refuses that change (0A000) as it does when the generated column keeps its type.
                if (dependency.DependentKind == "generated column" &&
                    // Stryker disable once string : a generated column is on the table whose column it uses, so its key always starts with that table's key and a dot
                    dependency.DependentKey.StartsWith(dependency.ReferencedKey + ".", StringComparison.Ordinal)
                    && removedColumns.TryGetValue(dependency.ReferencedKey, out var removed)
                    && removed.Contains(dependency.DependentKey[(dependency.ReferencedKey.Length + 1)..]))
                {
                    continue;
                }

                var what = dependency.ReferencedColumn is null
                    ? $"table {dependency.ReferencedKey}"
                    : $"column {dependency.ReferencedKey}.{dependency.ReferencedColumn}";
                Add(dependency, $"it uses {what}, which this publish changes, and PostgreSQL won't change it while the {dependency.DependentKind} exists");
            }
        }

        while (pending.TryDequeue(out var rebuilt))
        {
            var referencedKind = rebuilt.Kind switch
            {
                "view" or "materialized view" => "relation",
                "function" or "procedure" => "routine",
                "operator" => "operator",
                _ => null,
            };
            if (referencedKind is null)
            // Stryker disable once block,statement : every live dependency names a referenced kind, so none matches a null one
            {
                continue;
            }

            foreach (var dependency in graph.ReplacedDependencies)
            {
                if (dependency.ReferencedKind == referencedKind && string.Equals(dependency.ReferencedKey, rebuilt.Key, StringComparison.Ordinal))
                {
                    Add(dependency, $"it uses {rebuilt.Key}, which is dropped and recreated too");
                }
            }
        }

        return new DependentRebuilds(reasons, kinds);
    }

    /// <summary>
    /// True when <paramref name="newColumns"/> is <paramref name="oldColumns"/> with columns added at the end, the only change
    /// <c>CREATE OR REPLACE VIEW</c> can make to a view's output (G-104), or with columns renamed first (G-276). Also true when either list is unknown (the project view could
    /// not be rendered), which keeps the replace it had before.
    /// </summary>
    private static bool IsAppendOnly(IReadOnlyList<string> oldColumns, IReadOnlyList<string> newColumns)
        => oldColumns.Count == 0 || newColumns.Count == 0
            || ViewColumnRenames.Plan(oldColumns, newColumns) is not null;

    /// <summary>
    /// The live names of the columns of a table that the alter to <paramref name="newTable"/> drops, retypes (or gives another collation, G-356:
    /// <paramref name="recollatedColumns"/>, by their names in the project), or drops and adds (a changed generated expression): the changes
    /// PostgreSQL refuses while a view uses the column. Matches the statements <see cref="AlterOperation"/> emits, including explicit renames.
    /// </summary>
    public static IReadOnlySet<string> ColumnsChangedUnderDependents(TableDefinition oldTable, TableDefinition newTable, IReadOnlySet<string>? recollatedColumns = null)
        => ColumnChanges(oldTable, newTable, recollatedColumns ?? ColumnCollationChanges.Empty).Changed;

    /// <summary>
    /// The live names of the columns of a table that the alter to <paramref name="newTable"/> drops, or drops and adds again (a changed generated expression), and
    /// the generated ones it makes ordinary: a generated column among them is gone, or generated no more,
    /// when its columns change, so it is not in their way. One only retyped is still there, and is (G-401).
    /// </summary>
    private static IReadOnlySet<string> ColumnsNoLongerInTheWay(TableDefinition oldTable, TableDefinition newTable)
        => ColumnChanges(oldTable, newTable, ColumnCollationChanges.Empty).Removed;

    /// <summary>
    /// The columns the alter to <paramref name="newTable"/> drops and adds again, each live name with the project's: a generated one whose expression changes, and a
    /// virtual one made ordinary.
    /// </summary>
    private static IReadOnlyDictionary<string, string> ColumnsMadeAgain(TableDefinition oldTable, TableDefinition newTable)
        => ColumnChanges(oldTable, newTable, ColumnCollationChanges.Empty).MadeAgain;

    private static (IReadOnlySet<string> Changed, IReadOnlySet<string> Removed, IReadOnlyDictionary<string, string> MadeAgain) ColumnChanges(TableDefinition oldTable, TableDefinition newTable, IReadOnlySet<string> recollatedColumns)
    {
        var oldColumns = oldTable.Columns.ToDictionary(static column => column.Name, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var newColumns = newTable.Columns.ToDictionary(static column => column.Name, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var counterparts = new Dictionary<string, ColumnDefinition>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var newColumn in newTable.Columns)
        {
            if (!string.IsNullOrWhiteSpace(newColumn.RenamedFrom)
                && oldColumns.TryGetValue(newColumn.RenamedFrom, out var renamed)
                && !newColumns.ContainsKey(renamed.Name))
            {
                counterparts[renamed.Name] = newColumn;
            }
            else if (oldColumns.ContainsKey(newColumn.Name))
            {
                counterparts.TryAdd(newColumn.Name, newColumn);
            }
        }

        var changed = new HashSet<string>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        var madeAgain = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var oldColumn in oldTable.Columns)
        {
            if (!counterparts.TryGetValue(oldColumn.Name, out var newColumn))
            {
                changed.Add(oldColumn.Name);
                removed.Add(oldColumn.Name);
                continue;
            }

            var (oldGenerated, newGenerated) = ColumnDefinition.GetComparableGeneratedExpressions(oldColumn, newColumn);
            var expressionChanged = oldColumn.IsGenerated && newColumn.IsGenerated
                && (!string.Equals(oldGenerated, newGenerated, StringComparison.Ordinal) || oldColumn.IsVirtual != newColumn.IsVirtual);
            if (expressionChanged || (oldColumn.IsGenerated && !newColumn.IsGenerated))
            {
                removed.Add(oldColumn.Name);
            }

            // A virtual one made ordinary is dropped and added too (G-433).
            if (expressionChanged || (oldColumn is { IsGenerated: true, IsVirtual: true } && !newColumn.IsGenerated))
            {
                madeAgain.Add(oldColumn.Name, newColumn.Name);
            }

            if (madeAgain.ContainsKey(oldColumn.Name)
                || recollatedColumns.Contains(newColumn.Name)
                || !string.Equals(oldColumn.GetComparableTypeSignature(), newColumn.GetComparableTypeSignature(), StringComparison.Ordinal))
            {
                changed.Add(oldColumn.Name);
            }
        }

        return (changed, removed, madeAgain);
    }

    /// <summary>The script\'s refusal for a dependent the project doesn\'t have, which publish reports and will not run (G-103).</summary>
    /// <summary>
    /// The modified objects that PostgreSQL cannot change in place and that other objects of the project use, with those objects: a collation (G-148), and a text search
    /// dictionary or configuration whose template or parser changed (G-149), an enum type that loses or reorders a label (G-190), a domain whose collation changed (G-196), and a range type (G-465). Each would have to be dropped and created again, which PostgreSQL refuses while anything uses it.
    /// </summary>
    private static Dictionary<string, IReadOnlyList<string>> FindChangedObjectsInUse(IEnumerable<ModifiedChange> modifiedChanges, DependencyGraph graph)
    {
        var inUse = new Dictionary<string, IReadOnlyList<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var change in modifiedChanges.Where(static change => (change.NewNode is CollationDefinition or TextSearchDictionaryDefinition or TextSearchConfigurationDefinition or TypeDefinition { EnumLabels.Count: > 0 } or TypeDefinition { IsBaseType: true } or TypeDefinition { RangeOptions: not null } or TableDefinition or ForeignServerDefinition || IsDomainCollationChange(change))
                     && IsDropAndRecreateObject(change)))
        {
            // A routine, view, or other object that uses an enum is dropped and created again around it; what cannot be is a table (its columns) or another type.
            // A base type is rebuilt only when nothing uses it but its own support functions, which it is dropped and created again with, and what is put back on it
            // (G-267, the user's design of 2026-11-09, item 3: a rebuild under columns would be a later gap).
            var users = graph.GetDependents(change.NodeId)
                .Where(node => change.NewNode switch
                {
                    TypeDefinition { IsBaseType: true } baseType => !IsOwnSupportFunction(node.SemanticNode, baseType) && node.SemanticNode is not (GrantDefinition or OwnerDefinition),
                    // A foreign table moved to another server is dropped and created with what is on it (G-133); anything else that uses it refuses the move.
                    TableDefinition table => !IsCarriedWithForeignTable(node.SemanticNode, table),
                    // A server dropped and created again (G-132) takes its user mappings with it; a foreign table on it refuses the change (G-133).
                    ForeignServerDefinition => node.SemanticNode is TableDefinition,
                    // The object's own owner and grants are not users: they are put back after it is created again (G-378).
                    _ => change.NewNode is not TypeDefinition
                        ? node.SemanticNode is not (GrantDefinition or OwnerDefinition)
                        : node.SemanticNode is TableDefinition or ColumnDefinition or TypeDefinition,
                })
                .Select(static node => node.NodeId)
                // A database table the project keeps whose column's default names an enum uses it too, though the graph has no edge for it: PostgreSQL will not drop the
                // type under the default, so the type is rebuilt and the default moved to the new one (G-392).
                .Concat(change.NewNode is TypeDefinition { IsEnum: true }
                    ? graph.ReplacedTables.Values
                        .Where(table => graph.IsTargetNode(table.Key) && table.Columns.Any(column => !column.IsGenerated
                            && !string.IsNullOrWhiteSpace(column.RawDefaultExpression)
                            && column.ReferencedTypes.Contains(change.NodeId, Hkmast.Parser.SqlIdentifiers.NameComparer)))
                        .Select(static table => table.Key)
                    : [])
                .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
                .OrderBy(static id => DatabaseModel.ShownKey(id), StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (users.Length > 0)
            {
                inUse[change.NodeId] = users;
            }
        }

        return inUse;
    }

    /// <summary>What a foreign table is dropped and created with when it moves to another server (G-133): its columns and constraints, triggers, statistics, grants, and owner.</summary>
    internal static bool IsCarriedWithForeignTable(ISemanticNode node, TableDefinition table)
        => node switch
        {
            ColumnDefinition or GrantDefinition or OwnerDefinition => true,
            // Stryker disable once string : the pipeline gives every constraint its table, so the fallback is never taken
            ConstraintDefinition constraint => string.Equals(DatabaseModel.CreateKey(constraint.SchemaName, constraint.TableName ?? string.Empty), table.Key, StringComparison.Ordinal),
            // Stryker disable once string : the pipeline gives every trigger its table, so the fallback is never taken
            TriggerDefinition trigger => string.Equals(DatabaseModel.CreateKey(trigger.SchemaName, trigger.TableName ?? string.Empty), table.Key, StringComparison.Ordinal),
            StatisticsDefinition => true,
            _ => false,
        };

    /// <summary>True when <paramref name="node"/> is one of the functions <paramref name="baseType"/> names (G-267): its input, output, or another support function.</summary>
    // Stryker disable once string : the pipeline gives every function its schema, so the fallback is never taken
    internal static bool IsOwnSupportFunction(ISemanticNode node, TypeDefinition baseType)
        => node is FunctionDefinition function
            && baseType.BaseTypeOptions?.Functions.Values.Contains(Hkmast.Parser.SqlIdentifiers.JoinKey(function.SchemaName ?? "public", function.Name), StringComparer.Ordinal) == true;

    /// <summary>
    /// A domain whose collation changed (G-196): PostgreSQL has no <c>ALTER DOMAIN ... COLLATE</c>, so it is dropped and created again. Read from the diff's
    /// finding, which resolves both names in their models (G-355), so the two never disagree.
    /// </summary>
    private static bool IsDomainCollationChange(ModifiedChange change)
        => change.OldNode is TypeDefinition { DomainBaseType: not null } && change.NewNode is TypeDefinition { DomainBaseType: not null }
            && change.Details.Any(static detail => detail.PropertyName == nameof(TypeDefinition.DomainCollationName));

    private static SqlOperation BlockedChangedObject(ModifiedChange change, IReadOnlyList<string> users, string? swapRefusal = null)
    {
        var userList = string.Join(", ", users.Take(5).Select(DatabaseModel.ShownKey)) + (users.Count > 5 ? $" and {users.Count - 5} more" : string.Empty);
        if (IsDomainCollationChange(change))
        {
            return new BlockedOperation
            {
                NodeId = change.NodeId,
                NodeKind = change.NodeKind,
                Message = $"The domain {change.NodeId} changes its collation, but PostgreSQL cannot do that in place and refuses to drop a domain that {userList} use{(users.Count == 1 ? "s" : string.Empty)}. "
                    + "hkmast does not rebuild what uses it: create the domain under a new name with the new collation, change those columns to it (ALTER COLUMN ... TYPE new_domain), drop the old domain, and rename the new one.",
            };
        }

        if (change.NewNode is TableDefinition table)
        {
            return new BlockedOperation
            {
                NodeId = change.NodeId,
                NodeKind = change.NodeKind,
                Message = $"The foreign table {change.NodeId} {(table.IsForeign && change.OldNode is TableDefinition { IsForeign: true } ? "moves to another server" : table.IsForeign ? "becomes a foreign table" : "stops being a foreign table")}, which PostgreSQL cannot do in place, so it would have to be dropped and created again, and {userList} use{(users.Count == 1 ? "s" : string.Empty)} it. "
                    + "hkmast does not rebuild what uses a foreign table: change those objects first, or make the change by hand.",
            };
        }

        if (change.NewNode is ForeignServerDefinition)
        {
            return new BlockedOperation
            {
                NodeId = change.NodeId,
                NodeKind = change.NodeKind,
                Message = $"The server {DatabaseModel.DisplayKey(change.NodeId)} changes its wrapper or TYPE, which PostgreSQL cannot do in place, so it would have to be dropped and created again, and the foreign table{(users.Count == 1 ? string.Empty : "s")} {userList} {(users.Count == 1 ? "is" : "are")} on it. Make the change by hand, or move the foreign tables first.",
            };
        }

        if (change.NewNode is TypeDefinition { IsBaseType: true })
        {
            return new BlockedOperation
            {
                NodeId = change.NodeId,
                NodeKind = change.NodeKind,
                Message = $"The base type {change.NodeId} changes an option that PostgreSQL cannot change in place (ALTER TYPE ... SET changes only RECEIVE, SEND, TYPMOD_IN, TYPMOD_OUT, ANALYZE, SUBSCRIPT, and STORAGE), "
                    + $"so it would have to be dropped and created again with its functions, and {userList} use{(users.Count == 1 ? "s" : string.Empty)} it. "
                    + "hkmast does not rebuild what uses a base type: change those objects first, or make the change by hand.",
            };
        }

        if (change.NewNode is TypeDefinition { RangeOptions: not null })
        {
            // PostgreSQL has no ALTER TYPE that changes a range's subtype or its other options (G-465).
            return new BlockedOperation
            {
                NodeId = change.NodeId,
                NodeKind = change.NodeKind,
                Message = $"The range type {change.NodeId} changes its subtype or another option, which PostgreSQL cannot do in place, so it would have to be dropped and created again, with its multirange type, and {userList} use{(users.Count == 1 ? "s" : string.Empty)} it. "
                    + "hkmast does not rebuild what uses a range type: change those objects first, or make the change by hand: create the new range under another name (and another MULTIRANGE_TYPE_NAME), change the columns to it, drop the old type, and rename the new one.",
            };
        }

        if (change.NewNode is TypeDefinition && change.OldNode is TypeDefinition oldType && !oldType.IsEnum)
        {
            // A type that becomes an enum (G-469): PostgreSQL cannot change a type's kind in place.
            return new BlockedOperation
            {
                NodeId = change.NodeId,
                NodeKind = change.NodeKind,
                Message = $"The type {change.NodeId} changes from {KindOf(oldType)} to an enum type, which PostgreSQL cannot do in place, so it would have to be dropped and created again, and {userList} use{(users.Count == 1 ? "s" : string.Empty)} it. "
                    + "hkmast does not rebuild what uses a type that changes its kind: change those objects first, or make the change by hand.",
            };
        }

        if (change.NewNode is TypeDefinition)
        {
            // PostgreSQL has no ALTER TYPE ... DROP VALUE and no way to reorder labels; only inserting a label (ADD VALUE) is done in place (G-183). hkmast
            // rebuilds the type under table columns (G-191); what is refused here is the rest.
            return new BlockedOperation
            {
                NodeId = change.NodeId,
                NodeKind = change.NodeKind,
                Message = $"The enum type {change.NodeId} loses or reorders a label, which PostgreSQL cannot do in place, so hkmast rebuilds the type under the columns that use it; "
                    + $"it cannot here: {swapRefusal ?? $"{userList} use{(users.Count == 1 ? "s" : string.Empty)} it"}. "
                    + "Change that use first, or make the change by hand: rename the type, create the new one, change the columns to it (ALTER COLUMN ... TYPE ... USING column::text::new_type), and drop the old type. "
                    + "Adding a label, and renaming one marked -- @renamed-label: old -> new above the CREATE TYPE, are done in place.",
            };
        }

        var (what, kind, way) = change.NewNode switch
        {
            TextSearchDictionaryDefinition => ("text search dictionary", "template", "create the dictionary under a new name, point the configurations that use it at the new one, and drop the old one"),
            TextSearchConfigurationDefinition => ("text search configuration", "parser", "create the configuration under a new name, move what uses it, and drop the old one"),
            _ => ("collation", "definition", "create the collation under a new name, move the columns and indexes to it, and drop the old one"),
        };
        var list = string.Join(", ", users.Take(5).Select(DatabaseModel.DisplayKey)) + (users.Count > 5 ? $" and {users.Count - 5} more" : string.Empty);
        return new BlockedOperation
        {
            NodeId = change.NodeId,
            NodeKind = change.NodeKind,
            Message = $"The {what} {DatabaseModel.DisplayKey(change.NodeId)} changed its {kind}, but PostgreSQL cannot alter that and refuses to drop one that {list} use{(users.Count == 1 ? "s" : string.Empty)}. hkmast does not rebuild what uses it: {way}.",
        };
    }

    /// <summary>What kind of type a type is, for a message: a domain, a composite type, a range type, or a base type.</summary>
    private static string KindOf(TypeDefinition type)
        => SqlOperation.IsDomain(type) ? "a domain"
            : type.RangeOptions is not null ? "a range type"
            : type.IsBaseType ? "a base type"
            : "a composite type";

    private static SqlOperation BlockedDependent(string key, string kind, string reason)
        => new BlockedOperation
        {
            NodeId = key,
            NodeKind = kind switch
            {
                "policy" => ChangeNodeKind.Policy,
                "trigger" => ChangeNodeKind.Trigger,
                "function" => ChangeNodeKind.Function,
                "procedure" => ChangeNodeKind.Procedure,
                "generated column" => ChangeNodeKind.Table,
                "operator" => ChangeNodeKind.Operator,
                "rule" => ChangeNodeKind.Rule,
                // A default is its table's, and a domain's CHECK its type's (G-469).
                "default" => ChangeNodeKind.Table,
                "domain check" => ChangeNodeKind.Type,
                _ => ChangeNodeKind.View,
            },
            Message = kind == "other"
                ? $"{key} is in the way because {reason}. It is not something hkmast models, so it can't be recreated: drop it first, "
                    + "or change the routine only in ways CREATE OR REPLACE can make (the body, not its arguments or return type)."
                : kind == "generated column"
                // PostgreSQL 16 has no ALTER COLUMN ... SET EXPRESSION, so the column would have to be dropped and added, rewriting the
                // table; that is left to the user (the approved plan, decision 2).
                ? $"The generated column {key} is in the way because {reason}. PostgreSQL cannot change it in place, so hkmast does not "
                    + "drop and re-add it. Remove the generated column in one publish, make this change, and add it back in the next."
                : $"The {kind} {DatabaseModel.DisplayKey(key)} must be dropped and recreated because {reason}, but it is not in this project, so hkmast cannot recreate it. "
                    + "Add it to the project (or to its \"schemas\"), or drop it first.",
        };

    /// <summary>
    /// A column default or a domain CHECK that uses a routine being dropped (G-105) is taken off before anything is dropped and put back
    /// from the project once everything is created: <c>ALTER TABLE ... ALTER COLUMN ... DROP DEFAULT</c>/<c>SET DEFAULT</c>, and
    /// <c>ALTER DOMAIN ... DROP CONSTRAINT</c>/<c>ADD CONSTRAINT ... NOT VALID</c> then <c>VALIDATE CONSTRAINT</c>. Neither is an object that
    /// can be dropped on its own. False when the table or domain isn't the project's, which the caller refuses.
    /// </summary>
    private static bool TryDetachAndReattach(string key, string kind, string reason, DependencyGraph graph, List<SqlOperation> detaches, List<SqlOperation> reattaches)
    {
        // The column's or the constraint's name is the key's last part, quoted there when it has a dot in it (G-376).
        if (!Hkmast.Parser.SqlIdentifiers.TrySplitLastKeyPart(key, out var ownerKey, out var name)
            || ownerKey.Length == 0 || !graph.IsTargetNode(ownerKey) || !graph.Nodes.TryGetValue(ownerKey, out var owner))
        {
            return false;
        }

        if (kind == "default" && owner.SemanticNode is TableDefinition table)
        {
            var qualified = QuoteQualified(table.SchemaName, table.Name);
            detaches.Add(Statement(key, ChangeNodeKind.Table, $"ALTER TABLE {qualified} ALTER COLUMN {Quote(name)} DROP DEFAULT", $"the default of {key} is taken off here and put back below: {reason}."));
            if (table.Columns.FirstOrDefault(column => string.Equals(column.Name, name, StringComparison.Ordinal)) is { IsGenerated: false, RawDefaultExpression: { Length: > 0 } expression })
            {
                reattaches.Add(Statement(key, ChangeNodeKind.Table, $"ALTER TABLE {qualified} ALTER COLUMN {Quote(name)} SET DEFAULT {expression}", $"the default of {key} is put back."));
            }

            return true;
        }

        if (kind == "domain check" && owner.SemanticNode is TypeDefinition domain)
        {
            var qualified = QuoteQualified(domain.SchemaName, domain.Name);
            detaches.Add(Statement(key, ChangeNodeKind.Type, $"ALTER DOMAIN {qualified} DROP CONSTRAINT {Quote(name)}", $"the CHECK {key} is taken off here and put back below: {reason}."));
            if (domain.DomainCheckConstraints.FirstOrDefault(check => string.Equals(check.Name, name, StringComparison.Ordinal)) is { } check)
            {
                reattaches.Add(Statement(key, ChangeNodeKind.Type, $"ALTER DOMAIN {qualified} ADD CONSTRAINT {Quote(name)} CHECK ({check.RawExpression}) NOT VALID", $"the CHECK {key} is put back, then validated."));
                reattaches.Add(Statement(key, ChangeNodeKind.Type, $"ALTER DOMAIN {qualified} VALIDATE CONSTRAINT {Quote(name)}", null));
            }

            return true;
        }

        return false;
    }

    /// <summary>A table CHECK put back around a routine's drop: added <c>NOT VALID</c>, then validated (G-105, decision 3).</summary>
    private static SqlOperation[] ReaddCheck(CreateOperation create, ConstraintDefinition check)
    {
        // A check the project states NOT VALID is put back as it is and not validated (G-234).
        if (check.IsNotValid)
        {
            return [create];
        }

        return
        [
            Statement(create.NodeId, create.NodeKind, create.GenerateSql().TrimEnd().TrimEnd(';') + " NOT VALID", create.Reason),
            Statement(create.NodeId, create.NodeKind, $"ALTER TABLE {QuoteQualified(
                check.SchemaName,
                check.TableName ??
                // Stryker disable once string : a table's CHECK always has its table (the constraint is written on it), so the fallback is never taken
                string.Empty)} VALIDATE CONSTRAINT {Quote(check.Name)}", null),
        ];
    }

    /// <summary>
    /// The foreign keys that reference a primary key, unique constraint, or unique index this publish drops to create again (<paramref name="isDropped"/>), each
    /// made a rebuild of its own (G-368): PostgreSQL refuses to drop a key a foreign key uses (2BP01), so the foreign key is dropped before it and added again
    /// after it, from the project, with every option and its comment. A foreign key found only through the live model (one whose new definition references
    /// another key) gets the edge that puts its drop first. True when an edge was added, so the order must be computed again.
    /// </summary>
    private static bool AddReferencingForeignKeyRebuilds(
        DependencyGraph graph,
        Dictionary<string, ModifiedChange> modifiedByNodeId,
        IReadOnlyDictionary<string, AddedChange> addedByNodeId,
        IReadOnlyDictionary<string, RemovedChange> removedByNodeId,
        HashSet<string> forcedRebuilds,
        Dictionary<string, string> reasons,
        Func<ModifiedChange, bool> isDropped)
    {
        // Stryker disable once boolean : the order is computed again from a graph with no new edge, which gives the same order
        var edgeAdded = false;
        foreach (var key in modifiedByNodeId.Values.Where(change => IsReferenceableKey(change.OldNode) && isDropped(change)).ToArray())
        {
            var foreignKeyIds = graph.GetDependents(key.NodeId).Select(static node => node.NodeId)
                .Concat(graph.GetRetiredDependents(key.NodeId))
                .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
                .Where(id => graph.Nodes.TryGetValue(id, out var node) && IsForeignKey(node.SemanticNode))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var foreignKeyId in foreignKeyIds)
            {
                // One the project adds is created after the key already; one it removes is dropped before it by the live model's edge.
                if (!graph.IsTargetNode(foreignKeyId) || addedByNodeId.ContainsKey(foreignKeyId) || removedByNodeId.ContainsKey(foreignKeyId))
                {
                    continue;
                }

                // Stryker disable once logical,linq : a key depends only on its table and that table's types, never on a foreign key, so Reaches is false; and a second edge from a foreign key to its key changes no order
                if (!graph.GetDependencies(foreignKeyId).Any(node => string.Equals(node.NodeId, key.NodeId, StringComparison.Ordinal))
                    && !Reaches(graph, key.NodeId, foreignKeyId))
                {
                    graph.AddEdge(foreignKeyId, key.NodeId);
                    edgeAdded = true;
                }

                if (modifiedByNodeId.TryGetValue(foreignKeyId, out var foreignKeyChange) && isDropped(foreignKeyChange))
                {
                    continue;
                }

                forcedRebuilds.Add(foreignKeyId);
                reasons[foreignKeyId] = $"it references {key.NodeId}, which is dropped and created again, and PostgreSQL refuses to drop a key that a foreign key uses";
                if (!modifiedByNodeId.ContainsKey(foreignKeyId))
                {
                    var foreignKey = graph.Nodes[foreignKeyId].SemanticNode;
                    modifiedByNodeId[foreignKeyId] = new ModifiedChange
                    {
                        NodeId = foreignKeyId,
                        NodeKind = ChangeRecord.MapKind(foreignKey),
                        OldNode = foreignKey,
                        NewNode = foreignKey,
                        Details = [],
                    };
                }
            }
        }

        return edgeAdded;
    }

    /// <summary>
    /// What PostgreSQL drops with a view that this publish drops and creates again (G-171, G-367): its triggers and rules, and a materialized view's indexes and
    /// extended statistics. Each one the project keeps is made a rebuild of its own, dropped before the view and created again after it with its comment, state,
    /// and owner; one the project removes is dropped before the view. The views are those changed in a way that drops them (<see cref="IsViewDroppedByItsChange"/>)
    /// and those rebuilt around a change (<paramref name="forcedRebuilds"/>, G-103). The project's graph has no edge from a trigger, rule, or statistics object to
    /// its view, so one is added where needed; true when any was, so the order must be computed again.
    /// </summary>
    private static bool AddRebuiltViewDependents(
        DependencyGraph graph,
        IEnumerable<ModifiedChange> modifiedChanges,
        Dictionary<string, ModifiedChange> modifiedByNodeId,
        IReadOnlyDictionary<string, AddedChange> addedByNodeId,
        IReadOnlyDictionary<string, RemovedChange> removedByNodeId,
        HashSet<string> forcedRebuilds,
        Dictionary<string, string> reasons)
    {
        var views = modifiedChanges.Where(IsViewDroppedByItsChange).Select(static change => change.NodeId)
            .Concat(forcedRebuilds.Where(key => graph.IsTargetNode(key) && graph.Nodes.TryGetValue(key, out var node) && node.SemanticNode is ViewDefinition))
            .Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (views.Length == 0)
        {
            // Stryker disable once boolean : the order is computed again from a graph with no new edge, which gives the same order
            return false;
        }

        // Stryker disable once boolean : the order is computed again from a graph with no new edge, which gives the same order
        var edgeAdded = false;
        foreach (var viewKey in views)
        {
            var materialized = graph.Nodes.TryGetValue(viewKey, out var viewNode) && viewNode.SemanticNode is ViewDefinition { IsMaterialized: true };
            var what = materialized ? "materialized view" : "view";
            // Stryker disable once linq : the sort visits the nodes in the order the models list them, every view before every index, trigger, rule, and statistics object, and none of those is used by anything, so the view already comes before them; the edge only guards that, so the order they are taken in changes nothing
            foreach (var dependent in graph.Nodes.Values
                .Where(node => !string.Equals(node.NodeId, viewKey, StringComparison.Ordinal) && IsCarriedWithView(node.SemanticNode, viewKey))
                .OrderBy(static node => node.NodeId, StringComparer.OrdinalIgnoreCase)
                .ToArray())
            {
                if (addedByNodeId.ContainsKey(dependent.NodeId))
                {
                    continue;
                }

                // Stryker disable once all : the sort visits the nodes in the order the models list them, every view before every index, trigger, rule, and statistics object, and none of those is used by anything, so the view already comes before them; the edge only guards that
                if (!graph.GetDependencies(dependent.NodeId).Any(node => string.Equals(node.NodeId, viewKey, StringComparison.Ordinal))
                    && !Reaches(graph, viewKey, dependent.NodeId))
                {
                    graph.AddEdge(dependent.NodeId, viewKey);
                    edgeAdded = true;
                }

                if (!graph.IsTargetNode(dependent.NodeId) || removedByNodeId.ContainsKey(dependent.NodeId) || !forcedRebuilds.Add(dependent.NodeId))
                {
                    continue;
                }

                reasons[dependent.NodeId] = $"its {what} {viewKey} is dropped and created again";
                if (!modifiedByNodeId.ContainsKey(dependent.NodeId))
                {
                    modifiedByNodeId[dependent.NodeId] = new ModifiedChange
                    {
                        NodeId = dependent.NodeId,
                        NodeKind = ChangeRecord.MapKind(dependent.SemanticNode),
                        OldNode = dependent.SemanticNode,
                        NewNode = dependent.SemanticNode,
                        Details = [],
                    };
                }
            }
        }

        return edgeAdded;
    }

    /// <summary>True when PostgreSQL drops <paramref name="node"/> with the view <paramref name="viewKey"/> (G-367): a trigger or rule on it, an index or extended statistics on it.</summary>
    private static bool IsCarriedWithView(ISemanticNode node, string viewKey)
    {
        var (schemaName, relationName) = node switch
        {
            TriggerDefinition trigger => (trigger.SchemaName, trigger.TableName),
            RuleDefinition rule => (rule.SchemaName, rule.TableName),
            IndexDefinition index => (index.SchemaName, index.TableName),
            StatisticsDefinition statistics => (statistics.TableSchemaName ?? statistics.SchemaName, statistics.TableName),
            _ => (null, null),
        };
        return !string.IsNullOrWhiteSpace(relationName)
            && string.Equals(DatabaseModel.CreateKey(schemaName, relationName), viewKey, StringComparison.Ordinal);
    }

    /// <summary>A key a foreign key can reference (G-368): a primary key, a unique constraint, or a unique index.</summary>
    private static bool IsReferenceableKey(ISemanticNode node)
        => node switch
        {
            ConstraintDefinition { ConstraintType: { } type } => type.Trim().Equals("PRIMARY KEY", StringComparison.OrdinalIgnoreCase) || type.Trim().Equals("UNIQUE", StringComparison.OrdinalIgnoreCase),
            IndexDefinition { IsUnique: true } => true,
            // Stryker disable once boolean : only a key or a unique index has a foreign key among its dependents; the only table dropped and created again is a foreign table, which no foreign key is on or references
            _ => false,
        };

    private static bool IsForeignKey(ISemanticNode node)
        => node is ConstraintDefinition { ConstraintType: { } type } && type.Trim().Equals("FOREIGN KEY", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Adds to the graph, for each object being rebuilt that PostgreSQL records as using a routine being dropped, the edge the project may
    /// not have (a policy's expression, a CHECK), so its drop comes before the routine's and its create after (G-105); and the same for one that uses a view
    /// or table being dropped (a view the project no longer has use it, G-463). An edge that would
    /// close a cycle is left out. True when any was added, so the order must be computed again.
    /// </summary>
    private static bool AddLiveDependentEdges(DependencyGraph graph, IReadOnlySet<string> rebuilt, IReadOnlySet<string> droppedRoutines, IReadOnlySet<string> droppedRelations)
    {
        // Stryker disable once boolean : the order is computed again from a graph with no new edge, which gives the same order
        var added = false;
        foreach (var dependency in graph.ReplacedDependencies)
        {
            if (((dependency.ReferencedKind is "routine" or "operator" && droppedRoutines.Contains(dependency.ReferencedKey))
                    || (dependency.ReferencedKind == "relation" && droppedRelations.Contains(dependency.ReferencedKey)))
                && rebuilt.Contains(dependency.DependentKey)
                && graph.Nodes.ContainsKey(dependency.DependentKey)
                && graph.Nodes.ContainsKey(dependency.ReferencedKey)
                && !Reaches(graph, dependency.ReferencedKey, dependency.DependentKey))
            {
                graph.AddEdge(dependency.DependentKey, dependency.ReferencedKey);
                added = true;
            }
        }

        return added;
    }

    private static bool Reaches(DependencyGraph graph, string from, string to)
    {
        var seen = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        var pending = new Stack<string>([from]);
        while (pending.TryPop(out var current))
        {
            if (string.Equals(current, to, StringComparison.Ordinal))
            {
                return true;
            }

            if (seen.Add(current))
            {
                foreach (var next in graph.GetDependencies(current))
                {
                    pending.Push(next.NodeId);
                }
            }
        }

        return false;
    }

    /// <summary>
    /// The <c>COMMENT ON ...</c> that follows the creation of a constraint, a trigger, or a policy (G-161, G-163, G-164). These are created by statements that carry no comment (<c>ADD CONSTRAINT</c>, <c>CREATE TRIGGER</c>, <c>CREATE POLICY</c>), so a
    /// stated comment is set after them; and one that is dropped and created again would otherwise lose the comment the database had, so when the project states none the live one is put back
    /// (<paramref name="replaced"/>, from <see cref="DependencyGraph.ReplacedComments"/>).
    /// </summary>
    private static SqlOperation[] CommentAfterCreate(ISemanticNode node, string nodeId, ChangeNodeKind kind, DependencyGraph graph, bool replaced)
    {
        var target = node switch
        {
            ConstraintDefinition constraint => (Stated: constraint.CommentStated, Comment: constraint.Comment, constraint.SchemaName, constraint.TableName, constraint.Name, Generate: (Func<string?, string, string, string?, string>)CommentSqlHelper.GenerateConstraintComment),
            TriggerDefinition trigger => (Stated: trigger.CommentStated, Comment: trigger.Comment, trigger.SchemaName, trigger.TableName, trigger.Name, Generate: CommentSqlHelper.GenerateTriggerComment),
            PolicyDefinition policy => (Stated: policy.CommentStated, Comment: policy.Comment, policy.SchemaName, policy.TableName, policy.Name, Generate: CommentSqlHelper.GeneratePolicyComment),
            _ => default,
        };
        if (target.Generate is null)
        {
            return [];
        }

        var comment = target.Stated
            ? target.Comment
            : replaced && graph.ReplacedComments.TryGetValue(DependencyGraph.CommentKey(node), out var live) ? live : null;
        var statements = new List<SqlOperation>();
        if (comment is not null)
        {
            // Stryker disable once string : the pipeline gives every constraint, trigger, and policy its table, so the fallback is never taken
            statements.Add(Statement(nodeId, kind, target.Generate(target.SchemaName, target.TableName ?? string.Empty, target.Name, comment), null));
        }

        // A key's or exclusion constraint's index has a comment of its own, stated with COMMENT ON INDEX (G-295).
        if (node is ConstraintDefinition { IndexCommentStated: true, IndexComment: { } indexComment } keyConstraint)
        {
            statements.Add(Statement(nodeId, kind, CommentSqlHelper.GenerateConstraintIndexComment(keyConstraint.SchemaName, keyConstraint.Name, indexComment), null));
        }

        return [.. statements];
    }

    private static PreservedStatementOperation Statement(string nodeId, ChangeNodeKind kind, string sql, string? reason)
        => new() { NodeId = nodeId, NodeKind = kind, Statement = sql, Reason = reason };
}

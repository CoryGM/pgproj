using System.Collections.Frozen;
using Hkmast.Diff;
using Hkmast.Semantics;

namespace Hkmast.Deploy;

/// <summary>
/// The columns whose collation the diff found changed (G-356), by table. Publish follows the diff's verdict, which resolved each name against its model (G-355),
/// rather than comparing the names again without the models.
/// </summary>
internal static class ColumnCollationChanges
{
    /// <summary>The changed columns' names (as the project has them), keyed by their table's key.</summary>
    public static IReadOnlyDictionary<string, IReadOnlySet<string>> ByTable(IEnumerable<ModifiedChange> changes)
    {
        // Stryker disable once statement : ScriptGenerator, the only caller, passes the change set's modifications, never null
        ArgumentNullException.ThrowIfNull(changes);

        var byTable = new Dictionary<string, HashSet<string>>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var change in changes)
        {
            if (change.NewNode is ColumnDefinition { TableName: not null } column
                && change.Details.Any(static detail => detail.PropertyName == nameof(ColumnDefinition.CollationName)))
            {
                var key = DatabaseModel.CreateKey(column.SchemaName, column.TableName);
                if (!byTable.TryGetValue(key, out var columns))
                {
                    columns = new HashSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
                    byTable[key] = columns;
                }

                columns.Add(column.Name);
            }
        }

        return byTable.ToDictionary(static pair => pair.Key, static pair => (IReadOnlySet<string>)pair.Value.ToFrozenSet(Hkmast.Parser.SqlIdentifiers.NameComparer), Hkmast.Parser.SqlIdentifiers.NameComparer);
    }

    /// <summary>The changed columns of <paramref name="table"/>, or none.</summary>
    public static IReadOnlySet<string> Of(IReadOnlyDictionary<string, IReadOnlySet<string>> byTable, TableDefinition table)
    {
        // Stryker disable once statement : every caller passes the map ByTable built, never null
        ArgumentNullException.ThrowIfNull(byTable);
        // Stryker disable once statement : every caller passes a modified table's own definition, never null
        ArgumentNullException.ThrowIfNull(table);

        return byTable.TryGetValue(DatabaseModel.CreateKey(table.SchemaName, table.Name), out var columns) ? columns : Empty;
    }

    public static IReadOnlySet<string> Empty { get; } = FrozenSet<string>.Empty;
}

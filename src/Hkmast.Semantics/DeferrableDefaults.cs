namespace Hkmast.Semantics;

/// <summary>
/// The functions a table needs only for its columns' defaults (G-484). PostgreSQL needs such a function when the default is set, not when the table is created, so
/// one that reads the table back is not a cycle: the table is created without the default, then the function, and then the default is set.
/// </summary>
public static class DeferrableDefaults
{
    /// <summary>
    /// Each plain default of <paramref name="table"/> with each project function it calls. A function that a generated column or the partition key calls too is left
    /// out: those are part of <c>CREATE TABLE</c>, so the table does need it first.
    /// </summary>
    public static IReadOnlyList<(string Column, string FunctionKey)> Of(DatabaseModel model, TableDefinition table)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(table);

        var calls = table.Columns
            .SelectMany(column => column.ReferencedFunctions.Select(reference => (Column: column, Function: FunctionReferences.Resolve(model, table.SchemaName, reference))))
            .Where(static call => call.Function is not null)
            .ToArray();
        var neededAtCreate = calls
            .Where(static call => call.Column.IsGenerated)
            .Select(static call => call.Function!.Key)
            .ToHashSet(Hkmast.Parser.SqlIdentifiers.NameComparer);

        return calls
            .Where(call => !call.Column.IsGenerated
                && !string.IsNullOrWhiteSpace(call.Column.RawDefaultExpression)
                && !neededAtCreate.Contains(call.Function!.Key)
                && !table.PartitionKeyElements.Any(element => element.RawExpression?.Contains(call.Function.Name, StringComparison.OrdinalIgnoreCase) == true))
            .Select(static call => (call.Column.Name, call.Function!.Key))
            .Distinct()
            .ToArray();
    }

    /// <summary>True when <paramref name="node"/> is a table that refers to <paramref name="reference"/> only in its columns' defaults.</summary>
    internal static bool IsDefaultEdge(DatabaseModel model, ISemanticNode node, string reference)
        => node is TableDefinition table
            && model.Functions.ContainsKey(reference)
            && Of(model, table).Any(call => Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(call.FunctionKey, reference));
}

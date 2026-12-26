using Hkmast.Parser;

namespace Hkmast.Semantics;

/// <summary>
/// What the names in an expression stand for, so the types of an operator's operands can be known (G-407): the table whose columns a bare name (or
/// <c>NEW.n</c>, <c>OLD.n</c>) is, the domain <c>VALUE</c> is, and the parameters of the routine whose body it is. A name it cannot place has no known type,
/// and an operator used on it is matched by its name alone.
/// </summary>
public sealed class OperandScope
{
    private readonly TableDefinition? _table;
    private readonly TypeDefinition? _domain;
    private readonly IReadOnlyList<RoutineParameter> _parameters;
    private readonly bool _numbersParameters;

    private OperandScope(TableDefinition? table, TypeDefinition? domain, IReadOnlyList<RoutineParameter> parameters, bool numbersParameters)
    {
        _table = table;
        _domain = domain;
        _parameters = parameters;
        _numbersParameters = numbersParameters;
    }

    /// <summary>No names are known: only a cast's or a literal's type is.</summary>
    // Stryker disable once boolean : with no parameters, no parameter number is ever within the count, numbered or not
    public static OperandScope None { get; } = new(null, null, [], false);

    /// <summary>An expression on <paramref name="table"/> (a default, a <c>CHECK</c>, an index, a policy, a trigger's <c>WHEN</c>): its columns are known.</summary>
    // Stryker disable once boolean : with no parameters, no parameter number is ever within the count, numbered or not
    public static OperandScope ForTable(TableDefinition? table) => table is null ? None : new(table, null, [], false);

    /// <summary>A domain's <c>CHECK</c>: <c>VALUE</c> is a value of the domain.</summary>
    // Stryker disable once boolean : with no parameters, no parameter number is ever within the count, numbered or not
    public static OperandScope ForDomain(TypeDefinition? domain) => domain is null ? None : new(null, domain, [], false);

    /// <summary>A routine's body: its parameters are known, by name and by number (<c>$1</c>), and so are the columns of the tables its queries read.</summary>
    public static OperandScope ForRoutine(RoutineSignature? signature, bool numbersParameters = true)
        => signature is null ? None : new(null, null, signature.Parameters.Where(static parameter => parameter.IsArgument).ToArray(), numbersParameters);

    /// <summary>The operand's type in comparison form, or null when it is not known.</summary>
    internal string? TypeOf(OperatorOperand operand, DatabaseModel model, string? contextSchema)
    {
        if (operand.TypeName is not null)
        {
            return operand.TypeName;
        }

        if (operand.Parameter > 0)
        {
            return _numbersParameters && operand.Parameter <= _parameters.Count ? Canonical(_parameters[operand.Parameter - 1].DataType) : null;
        }

        return operand.ColumnParts is { Count: > 0 } parts ? ColumnType(parts, operand, model, contextSchema) : null;
    }

    private string? ColumnType(IReadOnlyList<string> parts, OperatorOperand operand, DatabaseModel model, string? contextSchema)
    {
        if (parts.Count > 1)
        {
            // A qualifier a query's FROM names is that relation; one that no scope has may still be the expression's own table (t.n, NEW.n, OLD.n).
            if (operand.Relation is { } relation)
            {
                return QueryBodyBindingPass.IsBuiltIn(relation)
                    || QueryBodyBindingPass.Resolve(model.Tables.Values, relation, contextSchema, model.SearchPathFor(contextSchema)) is not { } table
                    ? null
                    : TypeOfColumn(table, parts[^1]);
            }

            return _table is not null && NamesTable(parts, _table) ? TypeOfColumn(_table, parts[^1]) : null;
        }

        var name = parts[0];
        if (operand.ScopeItems.Count > 0)
        {
            // An unqualified name in a query is a column of one of its FROM items when one has it; it can be placed only when every item is a known table.
            var found = new List<string?>();
            foreach (var item in operand.ScopeItems)
            {
                if (item is null
                    || QueryBodyBindingPass.IsBuiltIn(item)
                    || QueryBodyBindingPass.Resolve(model.Tables.Values, item, contextSchema, model.SearchPathFor(contextSchema)) is not { } table)
                {
                    return null;
                }

                if (table.Columns.Any(column => string.Equals(column.Name, name, StringComparison.Ordinal)))
                {
                    found.Add(TypeOfColumn(table, name));
                }
            }

            if (found.Count > 0)
            {
                return found.Count == 1 ? found[0] : null;
            }
        }

        if (_domain is not null)
        {
            return string.Equals(name, "value", StringComparison.Ordinal) ? Canonical(_domain.Key) : null;
        }

        if (_table is not null && _table.Columns.Any(column => string.Equals(column.Name, name, StringComparison.Ordinal)))
        {
            return TypeOfColumn(_table, name);
        }

        var parameter = _parameters.Where(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal)).ToArray();
        return parameter.Length == 1 ? Canonical(parameter[0].DataType) : null;
    }

    private static bool NamesTable(IReadOnlyList<string> parts, TableDefinition table)
        => parts.Count switch
        {
            2 => string.Equals(parts[0], table.Name, StringComparison.Ordinal)
                || string.Equals(parts[0], "new", StringComparison.Ordinal)
                || string.Equals(parts[0], "old", StringComparison.Ordinal),
            3 => string.Equals(parts[0], table.SchemaName ?? "public", StringComparison.Ordinal) && string.Equals(parts[1], table.Name, StringComparison.Ordinal),
            _ => false,
        };

    private static string? TypeOfColumn(TableDefinition table, string name)
    {
        var column = table.Columns.FirstOrDefault(candidate => string.Equals(candidate.Name, name, StringComparison.Ordinal));
        if (column?.DataType is not { Length: > 0 } dataType)
        {
            return null;
        }

        var arrayMarks = dataType.EndsWith("[]", StringComparison.Ordinal) ? string.Empty : string.Concat(Enumerable.Repeat("[]", column.ArrayDimensions));
        return Canonical(dataType + arrayMarks);
    }

    // The schema written on the type is kept: OperatorReferences finds the type by it (G-482).
    private static string? Canonical(string? type) => string.IsNullOrWhiteSpace(type) ? null : RoutineTypeNames.CanonicalizeKeepingSchema(type);
}

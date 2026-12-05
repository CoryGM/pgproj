using System.Globalization;
using System.Text.Json;

namespace PgProj.Semantics;

/// <summary>
/// One operator expression as a reader found it in pg_query's tree (G-407): the operator's name as written (<c>===</c> or <c>schema.===</c>) and what
/// stands on each side of it, so the operator can be matched by its operand types where they are known. <see cref="Typed"/> is false for a form whose
/// operands are not one value each (<c>x IN (...)</c>, <c>x = ANY (array)</c>, <c>LIKE ... ESCAPE</c>, <c>BETWEEN</c>): such a use is matched by its name
/// alone, as every use was before.
/// </summary>
internal sealed record OperatorUse(string Name, bool Typed, OperatorOperand? Left, OperatorOperand? Right)
{
    /// <summary>A use known only by its name (a sort operator, a <c>regoper</c> literal).</summary>
    public static OperatorUse NameOnly(string name) => new(name, false, null, null);
}

/// <summary>
/// What stands on one side of an operator (G-407): a value of a known type (a cast, a typed or numeric literal), a column, a routine's parameter
/// (<c>$1</c>), or something whose type is not known without typing the expression (a function call, another operator, a string literal).
/// </summary>
internal sealed record OperatorOperand
{
    public static OperatorOperand Unknown { get; } = new();

    /// <summary>The type the operand has as written (a cast's type, a literal's), in comparison form; null when it is not written.</summary>
    public string? TypeName { get; init; }

    /// <summary>A column reference's name parts as written (<c>n</c>, <c>t.n</c>, <c>s.t.n</c>, <c>NEW.n</c>, <c>VALUE</c>); null for anything else.</summary>
    public IReadOnlyList<string>? ColumnParts { get; init; }

    /// <summary>For a qualified column in a query, the relation its qualifier names in the query's scopes; null when no scope has it.</summary>
    public QueryAstReader.Relation? Relation { get; init; }

    /// <summary>For an unqualified column in a query, the <c>FROM</c> items in scope, innermost first: a relation, or null for a subquery, a function, or a <c>WITH</c> name.</summary>
    public IReadOnlyList<QueryAstReader.Relation?> ScopeItems { get; init; } = [];

    /// <summary>A positional parameter's number (<c>$1</c> is 1); 0 for anything else.</summary>
    public int Parameter { get; init; }

    /// <summary>
    /// A quoted string literal (<c>'abc'</c>): PostgreSQL types it only when it resolves the operator, first as the other operand's type when that is known.
    /// </summary>
    public bool IsUntypedLiteral { get; init; }
}

/// <summary>Reads an <see cref="OperatorUse"/> from an <c>A_Expr</c> node (G-407).</summary>
internal static class OperatorUses
{
    /// <summary>
    /// The use an <c>A_Expr</c> makes of its operator, or null when it names none. <paramref name="readColumn"/> reads a <c>ColumnRef</c> operand, since
    /// what a column stands for depends on the reader's scopes.
    /// </summary>
    public static OperatorUse? Read(JsonElement expression, string name, Func<JsonElement, OperatorOperand> readColumn)
    {
        var kind = expression.TryGetProperty("kind", out var kindElement) ? kindElement.GetString() : "AEXPR_OP";

        // IS [NOT] DISTINCT FROM and NULLIF use = on their two operands as an operator expression does.
        if (kind is not ("AEXPR_OP" or "AEXPR_DISTINCT" or "AEXPR_NOT_DISTINCT" or "AEXPR_NULLIF"))
        {
            return new OperatorUse(name, false, null, null);
        }

        var left = expression.TryGetProperty("lexpr", out var leftElement) ? ReadOperand(leftElement, readColumn) : null;
        var right = expression.TryGetProperty("rexpr", out var rightElement) ? ReadOperand(rightElement, readColumn) : null;
        return new OperatorUse(name, true, left, right);
    }

    private static OperatorOperand ReadOperand(JsonElement node, Func<JsonElement, OperatorOperand> readColumn)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return OperatorOperand.Unknown;
        }

        foreach (var property in node.EnumerateObject())
        {
            switch (property.Name)
            {
                case "TypeCast":
                    return property.Value.TryGetProperty("typeName", out var typeName) && CastType(typeName) is { } type
                        ? new OperatorOperand { TypeName = type }
                        : OperatorOperand.Unknown;
                case "A_Const":
                    if (property.Value.TryGetProperty("sval", out _))
                    {
                        return new OperatorOperand { IsUntypedLiteral = true };
                    }

                    return LiteralType(property.Value) is { } literal ? new OperatorOperand { TypeName = literal } : OperatorOperand.Unknown;
                case "ColumnRef":
                    return readColumn(property.Value);
                case "ParamRef":
                    return property.Value.TryGetProperty("number", out var number) && number.TryGetInt32(out var parameter) && parameter > 0
                        ? new OperatorOperand { Parameter = parameter }
                        : OperatorOperand.Unknown;
                case "CollateClause":
                    // COLLATE changes no type.
                    return property.Value.TryGetProperty("arg", out var argument) ? ReadOperand(argument, readColumn) : OperatorOperand.Unknown;
            }
        }

        return OperatorOperand.Unknown;
    }

    /// <summary>A cast's type in comparison form, its array bounds kept; null when its name cannot be read (<c>%TYPE</c>).</summary>
    private static string? CastType(JsonElement typeName)
    {
        if (typeName.TryGetProperty("pct_type", out var percentType) && percentType.ValueKind == JsonValueKind.True)
        {
            return null;
        }

        if (!typeName.TryGetProperty("names", out var names) || names.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var item in names.EnumerateArray())
        {
            if (!item.TryGetProperty("String", out var text) || !text.TryGetProperty("sval", out var value) || value.GetString() is not { } part)
            {
                return null;
            }

            parts.Add(part);
        }

        if (parts.Count == 0)
        {
            return null;
        }

        var arrayMarks = typeName.TryGetProperty("arrayBounds", out var bounds) && bounds.ValueKind == JsonValueKind.Array
            ? string.Concat(Enumerable.Repeat("[]", bounds.GetArrayLength()))
            : string.Empty;
        return RoutineTypeNames.Canonicalize(string.Join('.', parts) + arrayMarks);
    }

    /// <summary>
    /// The type PostgreSQL gives a literal: <c>int4</c> for an integer that fits, else <c>int8</c>, else <c>numeric</c>; <c>numeric</c> for a decimal; <c>bool</c>
    /// for <c>true</c> and <c>false</c>. <c>NULL</c> and a bit string (<c>B'101'</c>) are not known.
    /// </summary>
    private static string? LiteralType(JsonElement constant)
    {
        if (constant.TryGetProperty("ival", out _))
        {
            return "int4";
        }

        if (constant.TryGetProperty("fval", out var real) && real.TryGetProperty("fval", out var realText) && realText.GetString() is { } text)
        {
            var digits = text.StartsWith('-') ? text[1..] : text;
            return digits.Length > 0 && digits.All(char.IsAsciiDigit)
                ? long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) ? "int8" : "numeric"
                : "numeric";
        }

        return constant.TryGetProperty("boolval", out _) ? "bool" : null;
    }
}

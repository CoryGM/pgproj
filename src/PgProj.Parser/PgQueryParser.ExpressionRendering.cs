using System.Text.Json;

namespace PgProj.Parser;

/// <summary>
/// Rebuilding an expression's text from its parse tree (G-390), the fallback for when the author's own text cannot be read
/// (<see cref="ReadExpressionText(JsonElement)"/>). The rebuilt text must parse back to the same tree, so every operator and construct is written in
/// the form PostgreSQL's grammar reads as that node (<c>x IN (1, 2)</c>, not <c>x = 1, 2</c>), and an operand is parenthesized where the
/// operator's precedence needs it (the tree has no parentheses of its own).
/// </summary>
public sealed partial class PgQueryParser
{
    // PostgreSQL's operator precedence, lowest first (gram.y), as the levels this renderer compares. An atom (a name, a constant, a call) is the highest.
    private const int PrecedenceOr = 1;
    private const int PrecedenceAnd = 2;
    private const int PrecedenceNot = 3;
    private const int PrecedenceIs = 4;
    private const int PrecedenceComparison = 5;
    private const int PrecedenceBetweenInLike = 6;
    private const int PrecedenceOtherOperator = 7;
    private const int PrecedenceAdditive = 8;
    private const int PrecedenceMultiplicative = 9;
    private const int PrecedenceExponent = 10;
    private const int PrecedenceCollate = 12;
    private const int PrecedenceUnarySign = 13;
    private const int PrecedenceSubscript = 14;
    private const int PrecedenceCast = 15;
    private const int PrecedenceAtom = 20;

    private static string RenderAExpr(JsonElement aExpr)
    {
        var kind = TryGetDirectStringProperty(aExpr, "kind") ?? "AEXPR_OP";
        var names = OperatorNameParts(aExpr);
        var opName = names.Count == 0 ? string.Empty : names[^1];
        var hasLeft = TryGetDirectProperty(aExpr, "lexpr", out var lexpr);
        var hasRight = TryGetDirectProperty(aExpr, "rexpr", out var rexpr);
        var precedence = AExprPrecedence(aExpr);

        switch (kind)
        {
            case "AEXPR_IN" when hasLeft && hasRight:
                return $"{Operand(lexpr, PrecedenceOtherOperator)} {(opName == "<>" ? "NOT IN" : "IN")} {RenderParenthesizedList(rexpr)}";
            case "AEXPR_BETWEEN" or "AEXPR_NOT_BETWEEN" or "AEXPR_BETWEEN_SYM" or "AEXPR_NOT_BETWEEN_SYM"
                when hasLeft && hasRight && ListItems(rexpr) is { Length: 2 } betweenBounds:
                var bounds = betweenBounds.Select(static bound => Operand(bound, PrecedenceOtherOperator)).ToArray();
                var notText = kind.Contains("NOT", StringComparison.Ordinal) ? "NOT " : string.Empty;
                var symmetric = kind.EndsWith("_SYM", StringComparison.Ordinal) ? "SYMMETRIC " : string.Empty;
                return $"{Operand(lexpr, PrecedenceOtherOperator)} {notText}BETWEEN {symmetric}{bounds[0]} AND {bounds[1]}";
            case "AEXPR_LIKE" or "AEXPR_ILIKE" when hasLeft && hasRight:
                var keyword = (kind == "AEXPR_LIKE" ? "LIKE" : "ILIKE");
                var negated = opName.StartsWith('!');
                return $"{Operand(lexpr, PrecedenceOtherOperator)} {(negated ? "NOT " : string.Empty)}{keyword} {RenderPattern(rexpr, "like_escape")}";
            case "AEXPR_SIMILAR" when hasLeft && hasRight:
                return $"{Operand(lexpr, PrecedenceOtherOperator)} {(opName.StartsWith('!') ? "NOT " : string.Empty)}SIMILAR TO {RenderPattern(rexpr, "similar_to_escape")}";
            case "AEXPR_DISTINCT" or "AEXPR_NOT_DISTINCT" when hasLeft && hasRight:
                return $"{Operand(lexpr, PrecedenceIs + 1)} IS {(kind == "AEXPR_NOT_DISTINCT" ? "NOT " : string.Empty)}DISTINCT FROM {Operand(rexpr, PrecedenceIs + 1)}";
            case "AEXPR_NULLIF" when hasLeft && hasRight:
                return $"NULLIF({RenderSqlFragment(lexpr)}, {RenderSqlFragment(rexpr)})";
            case "AEXPR_OP_ANY" or "AEXPR_OP_ALL" when hasLeft && hasRight:
                return $"{Operand(lexpr, precedence + 1)} {RenderOperator(names)} {(kind == "AEXPR_OP_ANY" ? "ANY" : "ALL")} ({RenderSqlFragment(rexpr)})";
        }

        if (hasLeft && hasRight)
        {
            // Left-associative, except the comparisons and the other non-associative levels, which need the left operand to bind tighter too.
            var leftMinimum = precedence <= PrecedenceBetweenInLike ? precedence + 1 : precedence;
            return $"{Operand(lexpr, leftMinimum)} {RenderOperator(names)} {Operand(rexpr, precedence + 1)}";
        }

        if (hasRight)
        {
            return $"{RenderOperator(names)} {Operand(rexpr, precedence)}";
        }

        if (hasLeft)
        {
            return $"{Operand(lexpr, precedence)} {RenderOperator(names)}";
        }

        return opName;
    }

    private static List<string> OperatorNameParts(JsonElement aExpr)
    {
        var parts = new List<string>();
        if (TryGetDirectProperty(aExpr, "name", out var name) && name.ValueKind == JsonValueKind.Array)
        {
            foreach (var part in name.EnumerateArray())
            {
                var text = TryGetStringPropertyRecursive(part, "sval") ?? TryGetStringPropertyRecursive(part, "str") ?? (part.ValueKind == JsonValueKind.String ? part.GetString() : null);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    parts.Add(text);
                }
            }
        }

        return parts;
    }

    /// <summary>An operator as written: <c>+</c>, or <c>OPERATOR(pg_catalog.+)</c> when the name is qualified.</summary>
    private static string RenderOperator(List<string> names)
        => names.Count switch
        {
            0 => string.Empty,
            1 => names[0],
            _ => $"OPERATOR({string.Join('.', names.Take(names.Count - 1).Select(SqlIdentifiers.QuoteName))}.{names[^1]})",
        };

    private static int AExprPrecedence(JsonElement aExpr)
    {
        var kind = TryGetDirectStringProperty(aExpr, "kind") ?? "AEXPR_OP";
        switch (kind)
        {
            case "AEXPR_IN" or "AEXPR_BETWEEN" or "AEXPR_NOT_BETWEEN" or "AEXPR_BETWEEN_SYM" or "AEXPR_NOT_BETWEEN_SYM" or "AEXPR_LIKE" or "AEXPR_ILIKE" or "AEXPR_SIMILAR":
                return PrecedenceBetweenInLike;
            case "AEXPR_DISTINCT" or "AEXPR_NOT_DISTINCT":
                return PrecedenceIs;
            case "AEXPR_NULLIF":
                return PrecedenceAtom;
        }

        var names = OperatorNameParts(aExpr);
        var isUnary = !TryGetDirectProperty(aExpr, "lexpr", out _);
        if (names.Count != 1)
        {
            return PrecedenceOtherOperator;
        }

        return names[0] switch
        {
            "+" or "-" when isUnary => PrecedenceUnarySign,
            "+" or "-" => PrecedenceAdditive,
            "*" or "/" or "%" => PrecedenceMultiplicative,
            "^" => PrecedenceExponent,
            "<" or ">" or "=" or "<=" or ">=" or "<>" or "!=" => PrecedenceComparison,
            _ => PrecedenceOtherOperator,
        };
    }

    /// <summary>The pattern of a LIKE, ILIKE or SIMILAR TO, with its ESCAPE: the tree holds it as a call of <paramref name="escapeFunction"/>.</summary>
    private static string RenderPattern(JsonElement pattern, string escapeFunction)
    {
        if (TryGetDirectProperty(pattern, "FuncCall", out var call)
            && TryGetDirectProperty(call, "funcname", out var funcName) && funcName.ValueKind == JsonValueKind.Array && funcName.GetArrayLength() > 0
            && TryGetStringPropertyRecursive(funcName[funcName.GetArrayLength() - 1], "sval") == escapeFunction
            && TryGetDirectProperty(call, "args", out var args) && args.ValueKind == JsonValueKind.Array && args.GetArrayLength() is 1 or 2)
        {
            var text = Operand(args[0], PrecedenceOtherOperator);
            return args.GetArrayLength() == 2 ? $"{text} ESCAPE {Operand(args[1], PrecedenceOtherOperator)}" : text;
        }

        return Operand(pattern, PrecedenceOtherOperator);
    }

    /// <summary>The items of a <c>{"List": {"items": [...]}}</c> node, or of a bare array; null for anything else.</summary>
    private static JsonElement[]? ListItems(JsonElement list)
    {
        if (TryGetDirectProperty(list, "List", out var listNode) && TryGetDirectProperty(listNode, "items", out var items))
        {
            list = items;
        }

        return list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToArray() : null;
    }

    private static string RenderParenthesizedList(JsonElement list)
    {
        var items = list;
        if (TryGetDirectProperty(list, "List", out var listNode) && TryGetDirectProperty(listNode, "items", out var listItems))
        {
            items = listItems;
        }

        return items.ValueKind == JsonValueKind.Array
            ? "(" + string.Join(", ", items.EnumerateArray().Select(RenderSqlFragment)) + ")"
            : "(" + RenderSqlFragment(items) + ")";
    }

    private static string RenderBoolExpr(JsonElement boolExpr)
    {
        var boolOp = TryGetDirectStringProperty(boolExpr, "boolop") ?? string.Empty;
        if (!TryGetDirectProperty(boolExpr, "args", out var args) || args.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        var precedence = BoolExprPrecedence(boolExpr);
        var rendered = args.EnumerateArray()
            .Select(arg => Operand(arg, boolOp == "NOT_EXPR" ? precedence : precedence + 1))
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        return boolOp switch
        {
            "AND_EXPR" => string.Join(" AND ", rendered),
            "OR_EXPR" => string.Join(" OR ", rendered),
            "NOT_EXPR" => rendered.Length > 0 ? $"NOT {rendered[0]}" : "NOT",
            _ => string.Join(' ', rendered),
        };
    }

    private static int BoolExprPrecedence(JsonElement boolExpr)
        => TryGetDirectStringProperty(boolExpr, "boolop") switch
        {
            "OR_EXPR" => PrecedenceOr,
            "NOT_EXPR" => PrecedenceNot,
            _ => PrecedenceAnd,
        };

    private static string RenderNullTest(JsonElement nullTest)
    {
        var argText = TryGetDirectProperty(nullTest, "arg", out var arg) ? Operand(arg, PrecedenceIs + 1) : string.Empty;
        var testType = TryGetDirectStringProperty(nullTest, "nulltesttype") ?? "IS_NULL";
        return string.Equals(testType, "IS_NOT_NULL", StringComparison.Ordinal)
            ? $"{argText} IS NOT NULL"
            : $"{argText} IS NULL";
    }

    private static string RenderBooleanTest(JsonElement booleanTest)
    {
        var argText = TryGetDirectProperty(booleanTest, "arg", out var arg) ? Operand(arg, PrecedenceIs + 1) : string.Empty;
        var test = TryGetDirectStringProperty(booleanTest, "booltesttype") ?? "IS_TRUE";
        var text = test.StartsWith("IS_NOT_", StringComparison.Ordinal) ? "IS NOT " + test["IS_NOT_".Length..] : "IS " + test["IS_".Length..];
        return $"{argText} {text}";
    }

    private static string RenderTypeCast(JsonElement typeCast)
    {
        var argText = TryGetDirectProperty(typeCast, "arg", out var arg) ? Operand(arg, PrecedenceSubscript) : string.Empty;
        var typeText = TryGetDirectProperty(typeCast, "typeName", out var typeName) ? RenderTypeNameWithModifiers(typeName) : null;

        return string.IsNullOrEmpty(typeText) ? argText : $"{argText}::{typeText}";
    }

    /// <summary>A type name with its modifiers and array bounds: <c>pg_catalog.numeric(5, 2)[]</c>.</summary>
    private static string? RenderTypeNameWithModifiers(JsonElement typeName)
    {
        var name = RenderQuotedName(typeName, "names", SqlIdentifiers.QuotePlain);
        if (string.IsNullOrEmpty(name))
        {
            return name;
        }

        if (TryGetDirectProperty(typeName, "typmods", out var modifiers) && modifiers.ValueKind == JsonValueKind.Array && modifiers.GetArrayLength() > 0)
        {
            name += "(" + string.Join(", ", modifiers.EnumerateArray().Select(RenderSqlFragment)) + ")";
        }

        if (TryGetDirectProperty(typeName, "arrayBounds", out var bounds) && bounds.ValueKind == JsonValueKind.Array)
        {
            foreach (var bound in bounds.EnumerateArray())
            {
                var size = RenderSqlFragment(bound);
                name += size is "-1" ? "[]" : $"[{size}]";
            }
        }

        return name;
    }

    private static string RenderFuncCall(JsonElement funcCall)
    {
        var name = RenderQuotedName(funcCall, "funcname", SqlIdentifiers.QuotePlain) ?? string.Empty;
        var variadic = TryGetDirectProperty(funcCall, "func_variadic", out var variadicFlag) && variadicFlag.ValueKind == JsonValueKind.True;
        var arguments = new List<string>();
        if (TryGetDirectProperty(funcCall, "args", out var argsElement) && argsElement.ValueKind == JsonValueKind.Array)
        {
            var items = argsElement.EnumerateArray().ToArray();
            for (var index = 0; index < items.Length; index++)
            {
                arguments.Add((variadic && index == items.Length - 1 ? "VARIADIC " : string.Empty) + RenderSqlFragment(items[index]));
            }
        }

        var star = TryGetDirectProperty(funcCall, "agg_star", out var starFlag) && starFlag.ValueKind == JsonValueKind.True;
        var distinct = TryGetDirectProperty(funcCall, "agg_distinct", out var distinctFlag) && distinctFlag.ValueKind == JsonValueKind.True;
        var text = $"{name}({(distinct ? "DISTINCT " : string.Empty)}{(star ? "*" : string.Join(", ", arguments))}";
        if (TryGetDirectProperty(funcCall, "agg_order", out var order) && order.ValueKind == JsonValueKind.Array && order.GetArrayLength() > 0)
        {
            text += " ORDER BY " + string.Join(", ", order.EnumerateArray().Select(RenderSortBy));
        }

        text += ")";
        if (TryGetDirectProperty(funcCall, "agg_filter", out var filter))
        {
            text += $" FILTER (WHERE {RenderSqlFragment(filter)})";
        }

        return text;
    }

    private static string RenderSortBy(JsonElement item)
    {
        if (!TryGetDirectProperty(item, "SortBy", out var sort))
        {
            return RenderSqlFragment(item);
        }

        var text = TryGetDirectProperty(sort, "node", out var node) ? RenderSqlFragment(node) : string.Empty;
        text += TryGetDirectStringProperty(sort, "sortby_dir") switch
        {
            "SORTBY_ASC" => " ASC",
            "SORTBY_DESC" => " DESC",
            _ => string.Empty,
        };
        text += TryGetDirectStringProperty(sort, "sortby_nulls") switch
        {
            "SORTBY_NULLS_FIRST" => " NULLS FIRST",
            "SORTBY_NULLS_LAST" => " NULLS LAST",
            _ => string.Empty,
        };
        return text;
    }

    /// <summary>
    /// The text of an expression node of a kind other than the ones <see cref="RenderSqlObject"/> reads first, or null when it is not one.
    /// </summary>
    private static string? RenderOtherExpression(JsonElement element)
    {
        if (TryGetDirectProperty(element, "BooleanTest", out var booleanTest))
        {
            return RenderBooleanTest(booleanTest);
        }

        if (TryGetDirectProperty(element, "CaseExpr", out var caseExpr))
        {
            return RenderCase(caseExpr);
        }

        if (TryGetDirectProperty(element, "CoalesceExpr", out var coalesce))
        {
            return $"COALESCE({RenderArgs(coalesce, "args")})";
        }

        if (TryGetDirectProperty(element, "MinMaxExpr", out var minMax))
        {
            return $"{(TryGetDirectStringProperty(minMax, "op") == "IS_LEAST" ? "LEAST" : "GREATEST")}({RenderArgs(minMax, "args")})";
        }

        if (TryGetDirectProperty(element, "A_ArrayExpr", out var array))
        {
            return "ARRAY" + RenderArrayElements(array);
        }

        if (TryGetDirectProperty(element, "A_Indirection", out var indirection))
        {
            return RenderIndirection(indirection);
        }

        if (TryGetDirectProperty(element, "CollateClause", out var collate))
        {
            var argText = TryGetDirectProperty(collate, "arg", out var arg) ? Operand(arg, PrecedenceCollate) : string.Empty;
            return $"{argText} COLLATE {RenderQuotedName(collate, "collname", SqlIdentifiers.QuoteName)}";
        }

        if (TryGetDirectProperty(element, "RowExpr", out var row))
        {
            var args = RenderArgs(row, "args");
            return (TryGetDirectStringProperty(row, "row_format") ?? string.Empty).Contains("IMPLICIT", StringComparison.Ordinal) ? $"({args})" : $"ROW({args})";
        }

        if (TryGetDirectProperty(element, "SQLValueFunction", out var valueFunction))
        {
            return RenderValueFunction(valueFunction);
        }

        if (TryGetDirectProperty(element, "ParamRef", out var param))
        {
            return "$" + (TryGetDirectProperty(param, "number", out var number) && number.ValueKind == JsonValueKind.Number ? number.ToString() : "0");
        }

        if (TryGetDirectProperty(element, "NamedArgExpr", out var named))
        {
            var value = TryGetDirectProperty(named, "arg", out var namedArg) ? RenderSqlFragment(namedArg) : string.Empty;
            return $"{SqlIdentifiers.QuotePlain(TryGetDirectStringProperty(named, "name") ?? string.Empty)} => {value}";
        }

        return null;
    }

    private static string RenderArgs(JsonElement node, string property)
        => TryGetDirectProperty(node, property, out var args) && args.ValueKind == JsonValueKind.Array
            ? string.Join(", ", args.EnumerateArray().Select(RenderSqlFragment))
            : string.Empty;

    private static string RenderCase(JsonElement caseExpr)
    {
        var text = "CASE";
        if (TryGetDirectProperty(caseExpr, "arg", out var arg))
        {
            text += " " + RenderSqlFragment(arg);
        }

        if (TryGetDirectProperty(caseExpr, "args", out var whens) && whens.ValueKind == JsonValueKind.Array)
        {
            foreach (var when in whens.EnumerateArray())
            {
                if (TryGetDirectProperty(when, "CaseWhen", out var caseWhen))
                {
                    var condition = TryGetDirectProperty(caseWhen, "expr", out var expr) ? RenderSqlFragment(expr) : string.Empty;
                    var result = TryGetDirectProperty(caseWhen, "result", out var resultExpr) ? RenderSqlFragment(resultExpr) : string.Empty;
                    text += $" WHEN {condition} THEN {result}";
                }
            }
        }

        if (TryGetDirectProperty(caseExpr, "defresult", out var defaultResult))
        {
            text += " ELSE " + RenderSqlFragment(defaultResult);
        }

        return text + " END";
    }

    /// <summary>The bracketed elements of an array constructor; a nested array's own elements are written without ARRAY.</summary>
    private static string RenderArrayElements(JsonElement array)
    {
        if (!TryGetDirectProperty(array, "elements", out var elements) || elements.ValueKind != JsonValueKind.Array)
        {
            return "[]";
        }

        var rendered = elements.EnumerateArray().Select(element =>
            TryGetDirectProperty(element, "A_ArrayExpr", out var nested) ? RenderArrayElements(nested) : RenderSqlFragment(element));
        return "[" + string.Join(", ", rendered) + "]";
    }

    private static string RenderIndirection(JsonElement indirection)
    {
        if (!TryGetDirectProperty(indirection, "arg", out var arg))
        {
            return string.Empty;
        }

        var steps = TryGetDirectProperty(indirection, "indirection", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToArray() : [];
        var isColumn = TryGetDirectProperty(arg, "ColumnRef", out _) || TryGetDirectProperty(arg, "ParamRef", out _);
        var startsWithField = steps.Length > 0 && !TryGetDirectProperty(steps[0], "A_Indices", out _);
        var text = isColumn && !startsWithField ? RenderSqlFragment(arg) : "(" + RenderSqlFragment(arg) + ")";
        foreach (var step in steps)
        {
            if (TryGetDirectProperty(step, "A_Indices", out var indices))
            {
                var lower = TryGetDirectProperty(indices, "lidx", out var lidx) ? RenderSqlFragment(lidx) : string.Empty;
                var upper = TryGetDirectProperty(indices, "uidx", out var uidx) ? RenderSqlFragment(uidx) : string.Empty;
                var slice = TryGetDirectProperty(indices, "is_slice", out var sliceFlag) && sliceFlag.ValueKind == JsonValueKind.True;
                text += slice ? $"[{lower}:{upper}]" : $"[{upper}]";
            }
            else if (TryGetDirectProperty(step, "A_Star", out _))
            {
                text += ".*";
            }
            else
            {
                text += "." + SqlIdentifiers.QuoteName(TryGetStringPropertyRecursive(step, "sval") ?? string.Empty);
            }
        }

        return text;
    }

    private static string RenderValueFunction(JsonElement valueFunction)
    {
        var op = TryGetDirectStringProperty(valueFunction, "op") ?? string.Empty;
        var name = op.StartsWith("SVFOP_", StringComparison.Ordinal) ? op["SVFOP_".Length..].ToLowerInvariant() : op.ToLowerInvariant();
        var modifierSuffix = name.EndsWith("_n", StringComparison.Ordinal);
        if (modifierSuffix)
        {
            name = name[..^2];
        }

        return modifierSuffix && TryGetDirectProperty(valueFunction, "typmod", out var typmod) ? $"{name}({typmod})" : name;
    }

    /// <summary>
    /// <paramref name="element"/> as an operand of an operator that binds at <paramref name="minimum"/> (a precedence): in parentheses when it
    /// binds looser, since the tree has no parentheses and the text must read back as the same tree.
    /// </summary>
    private static string Operand(JsonElement element, int minimum)
    {
        var text = RenderSqlFragment(element);
        return Precedence(element) < minimum ? $"({text})" : text;
    }

    private static int Precedence(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return PrecedenceAtom;
        }

        if (TryGetDirectProperty(element, "A_Expr", out var aExpr))
        {
            return AExprPrecedence(aExpr);
        }

        if (TryGetDirectProperty(element, "BoolExpr", out var boolExpr))
        {
            return BoolExprPrecedence(boolExpr);
        }

        if (TryGetDirectProperty(element, "NullTest", out _) || TryGetDirectProperty(element, "BooleanTest", out _))
        {
            return PrecedenceIs;
        }

        if (TryGetDirectProperty(element, "CollateClause", out _))
        {
            return PrecedenceCollate;
        }

        if (TryGetDirectProperty(element, "TypeCast", out _))
        {
            return PrecedenceCast;
        }

        if (TryGetDirectProperty(element, "A_Indirection", out _))
        {
            return PrecedenceSubscript;
        }

        if (TryGetDirectProperty(element, "NamedArgExpr", out _))
        {
            return 0;
        }

        // A negative number is written with its sign, which binds like a unary minus: (-1)::int is not -1::int.
        if (TryGetDirectProperty(element, "A_Const", out var constant)
            && ((TryGetDirectProperty(constant, "ival", out var ival) && TryGetDirectProperty(ival, "ival", out var value) && value.ValueKind == JsonValueKind.Number && value.GetInt64() < 0)
                || (TryGetDirectProperty(constant, "fval", out var fval) && TryGetDirectStringProperty(fval, "fval") is { } text && text.StartsWith('-'))))
        {
            return PrecedenceUnarySign;
        }

        return PrecedenceAtom;
    }
}

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hkmast.Parser;

/// <summary>
/// Turns the parsed <c>WHEN</c> condition of a trigger into a form that is equal for every spelling PostgreSQL treats as the same
/// condition (G-40). The project side is text the author wrote; the live side is <c>pg_get_triggerdef</c>, which deparses the stored
/// expression: fully parenthesized, <c>!=</c> as <c>&lt;&gt;</c>, <c>LIKE</c> as <c>~~</c>, <c>BETWEEN</c> as two comparisons,
/// <c>IN (...)</c> as <c>= ANY (ARRAY[...])</c>, and a <c>::text</c> added to a string constant or a <c>varchar</c> column. Comparing
/// the text would report every one of those as a change, so both sides are compared as pg_query's syntax tree (which has no
/// parentheses, whitespace, or keyword case) with the rewrites above undone.
/// </summary>
/// <remarks>
/// The folds are deliberately conservative, because a fold that equates two conditions that differ hides a real change and
/// <c>publish</c> would report success and leave the trigger stale. A cast is dropped only where PostgreSQL adds it to a constant (a string
/// constant to <c>text</c>/<c>varchar</c>, a negative integer printed <c>'-1'::integer</c>, an integer constant cast to numeric where it is compared or meets
/// a numeric operand, but never where the cast changes the result, as in <c>a / 2::numeric</c> (G-364), the bare
/// constants of an <c>IN</c> list on a <c>varchar</c> column), or from
/// a <c>NEW.col</c> / <c>OLD.col</c> reference whose column the caller says is <c>varchar</c> (where PostgreSQL adds it itself), never from
/// any other operand. Nested <c>AND</c>/<c>OR</c> of the same kind are flattened, which is associativity. What is not folded (a typed
/// literal such as <c>'2020-01-01'::timestamp</c> that PostgreSQL renders with an explicit cast, a numeric constant against a
/// <c>numeric</c> column) can still read as a change, which recreates the trigger in the publish's transaction but never leaves a real
/// difference undetected.
/// </remarks>
public static class TriggerWhenConditionCanonicalizer
{
    private static readonly HashSet<string> SearchPathSchemas = new(StringComparer.OrdinalIgnoreCase) { "pg_catalog", "public" };

    /// <summary>
    /// Returns the canonical form of the condition, or null when there is none or the JSON cannot be read.
    /// <paramref name="columnBaseType"/> answers the base type name of a column of the trigger's table (or null when unknown).
    /// </summary>
    public static string? Canonicalize(string? whenConditionAstJson, Func<string, string?>? columnBaseType = null)
    {
        if (string.IsNullOrWhiteSpace(whenConditionAstJson))
        {
            return null;
        }

        try
        {
            var root = JsonNode.Parse(whenConditionAstJson, documentOptions: PgQueryJson.DocumentOptions);
            if (root is null)
            {
                return null;
            }

            var builder = new StringBuilder();
            Write(builder, Transform(root, columnBaseType));
            return builder.ToString();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// A key that only says where in the text a node was written, which two spellings of one expression do not share: <c>location</c>,
    /// the statement bounds, and the list bounds PostgreSQL 18 adds to an <c>IN</c> list (<c>rexpr_list_start</c>/<c>rexpr_list_end</c>) and an
    /// array constructor (<c>list_start</c>/<c>list_end</c>).
    /// </summary>
    internal static bool IsPositionKey(string key)
        => key is "location" or "stmt_len" or "stmt_location" or "list_start" or "list_end" or "rexpr_list_start" or "rexpr_list_end";

    private static JsonNode? Transform(JsonNode? node, Func<string, string?>? columnBaseType)
    {
        switch (node)
        {
            case JsonArray array:
                var items = new JsonArray();
                foreach (var item in array)
                {
                    items.Add(Transform(item, columnBaseType));
                }

                return items;
            case JsonObject obj:
                var result = new JsonObject();
                foreach (var (key, value) in obj)
                {
                    if (IsPositionKey(key))
                    {
                        continue;
                    }

                    result[key] = Transform(value, columnBaseType);
                }

                return Rewrite(result, columnBaseType);
            default:
                return node?.DeepClone();
        }
    }

    /// <summary>Applies the rewrites to a node whose children are already canonical.</summary>
    private static JsonNode Rewrite(JsonObject node, Func<string, string?>? columnBaseType)
    {
        if (node.Count != 1)
        {
            return node;
        }

        var (kind, value) = node.First();
        if (value is not JsonObject body)
        {
            return node;
        }

        return kind switch
        {
            "A_Expr" => RewriteExpression(node, body, columnBaseType),
            "TypeCast" => RewriteCast(node, body, columnBaseType),
            "BoolExpr" => FlattenBoolExpression(node, body),
            "FuncCall" => StripSearchPathSchema(node, body, "funcname"),
            "CoalesceExpr" or "MinMaxExpr" => FoldNumericCastsAmong(node, body, columnBaseType),
            "CaseExpr" => FoldNumericCastsInCase(node, body, columnBaseType),
            _ => node,
        };
    }

    private static JsonNode RewriteExpression(JsonObject node, JsonObject body, Func<string, string?>? columnBaseType)
    {
        var rewritten = RewriteExpressionSyntax(node, body, columnBaseType);
        return rewritten is JsonObject result ? FoldNumericCasts(result, columnBaseType) : rewritten;
    }

    private static JsonNode RewriteExpressionSyntax(JsonObject node, JsonObject body, Func<string, string?>? columnBaseType)
    {
        var kind = body["kind"]?.GetValue<string>();
        switch (kind)
        {
            case "AEXPR_LIKE" or "AEXPR_ILIKE":
                // The operator (~~, !~~, ~~*, !~~*) is what PostgreSQL stores; only the syntax that produced it differs.
                body["kind"] = "AEXPR_OP";
                return node;
            case "AEXPR_BETWEEN" or "AEXPR_NOT_BETWEEN" when TryGetPair(body["rexpr"], out var low, out var high) && body["lexpr"] is { } subject:
                var negated = kind == "AEXPR_NOT_BETWEEN";
                return new JsonObject
                {
                    ["BoolExpr"] = new JsonObject
                    {
                        ["boolop"] = negated ? "OR_EXPR" : "AND_EXPR",
                        ["args"] = new JsonArray(
                            FoldNumericCasts(Comparison(negated ? "<" : ">=", subject.DeepClone(), low.DeepClone()), columnBaseType),
                            FoldNumericCasts(Comparison(negated ? ">" : "<=", subject.DeepClone(), high.DeepClone()), columnBaseType)),
                    },
                };
            case "AEXPR_IN":
                var inOperator = body["name"] is JsonArray inName ? OperatorName(inName) : null;
                if (body["rexpr"]?["List"]?["items"] is JsonArray inItems && (inOperator == "=" || inOperator == "<>"))
                {
                    body["kind"] = inOperator == "=" ? "AEXPR_OP_ANY" : "AEXPR_OP_ALL";
                    body["rexpr"] = new JsonObject { ["A_ArrayExpr"] = new JsonObject { ["elements"] = inItems.DeepClone() } };
                }

                return node;
            default:
                return node;
        }
    }

    private static JsonNode RewriteCast(JsonObject node, JsonObject body, Func<string, string?>? columnBaseType)
    {
        var typeName = body["typeName"] as JsonObject ?? new JsonObject();
        StripSearchPathSchema(node, typeName, "names");

        var names = (typeName["names"] as JsonArray)?.Select(StringValue).ToArray() ?? [];
        var isArray = typeName["arrayBounds"] is not null;
        var hasModifiers = typeName["typmods"] is not null;
        if (body["arg"] is not JsonObject argument || names.Length != 1 || hasModifiers)
        {
            return node;
        }

        var target = names[0];

        // PostgreSQL types a string constant by what it is compared with: 'x'::text, 'x'::character varying.
        if (!isArray && target is "text" or "varchar" && argument["A_Const"]?["sval"] is not null)
        {
            return argument.DeepClone();
        }

        // A text search configuration or dictionary named by a string constant is printed 'english'::regconfig; the author wrote 'english', which the
        // function's regconfig parameter makes the same value (G-186).
        if (!isArray && target is "regconfig" or "regdictionary" && argument["A_Const"]?["sval"] is not null)
        {
            return argument.DeepClone();
        }

        // PostgreSQL prints a negative integer constant quoted and cast ('-1'::integer), where the author wrote -1.
        if (!isArray && target is "int2" or "int4" or "int8"
            && argument["A_Const"]?["sval"]?["sval"]?.GetValue<string>() is { } digits
            && long.TryParse(digits, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var number)
            && number.ToString(System.Globalization.CultureInfo.InvariantCulture) == digits)
        {
            return new JsonObject { ["A_Const"] = new JsonObject { ["ival"] = number == 0 ? new JsonObject() : new JsonObject { ["ival"] = number } } };
        }

        // An integer constant cast to numeric ((0)::numeric) is folded by the expression around it, which knows whether the cast changes the meaning
        // (G-364, FoldNumericCasts).

        // A varchar column in IN (...) is printed as (ARRAY['a'::character varying, ...])::text[]; the author wrote the bare constants.
        if (isArray && target == "text" && argument["A_ArrayExpr"]?["elements"] is JsonArray elements
            && elements.All(static element => element?["A_Const"]?["sval"] is not null))
        {
            return argument.DeepClone();
        }

        // varchar has no equality operator of its own, so PostgreSQL compares (new.col)::text; the author wrote new.col.
        if (!isArray && target == "text"
            && argument["ColumnRef"]?["fields"] is JsonArray fields
            && ColumnOf(fields) is { } column
            && columnBaseType?.Invoke(column) is "varchar")
        {
            return argument.DeepClone();
        }

        // The same for a value the author cast to varchar (c::varchar <> '' is stored ((c)::character varying)::text <> ''::text, G-480).
        if (!isArray && target == "text"
            && argument["TypeCast"]?["typeName"] is JsonObject innerType
            && innerType["arrayBounds"] is null
            && (innerType["names"] as JsonArray)?.Select(StringValue).LastOrDefault() is "varchar")
        {
            return argument.DeepClone();
        }

        return node;
    }

    private static readonly HashSet<string> ComparisonOperators = new(StringComparer.Ordinal) { "=", "<>", "<", ">", "<=", ">=" };

    private static readonly HashSet<string> ArithmeticOperators = new(StringComparer.Ordinal) { "+", "-", "*", "/", "%", "^" };

    /// <summary>
    /// The key added to an expression that the folds below found to be evaluated as <c>numeric</c>. pg_query never writes it, so it only ever marks a fold: two
    /// expressions compare equal only when both are numeric or neither is.
    /// </summary>
    private const string NumericMarker = "hkmastNumeric";

    /// <summary>
    /// Folds the <c>numeric</c> casts PostgreSQL adds itself (G-364), in an expression whose operands are already canonical. PostgreSQL makes the operands of an
    /// operator meet in one type: an integer constant or an integer column met by a numeric operand is printed <c>(2)::numeric</c> or <c>(a)::numeric</c>, which the
    /// author did not write. Such a cast is dropped only where it does not change the meaning:
    /// <list type="bullet">
    /// <item>on an operand of a comparison (<c>=</c>, <c>&lt;&gt;</c>, <c>&lt;</c>, ..., <c>IS [NOT] DISTINCT FROM</c>, and <c>= ANY</c>/<c>&lt;&gt; ALL</c> over an
    /// array): an integer is exactly a numeric, so the comparison has the same result either way;</item>
    /// <item>on an operand of arithmetic (<c>+ - * / % ^</c>), <c>NULLIF</c>, <c>COALESCE</c>, <c>GREATEST</c>/<c>LEAST</c>, or the results of a <c>CASE</c>, when one
    /// operand is numeric: the expression is then evaluated as numeric whichever operand carries the cast, so the casts are dropped and the expression is marked
    /// numeric (<see cref="NumericMarker"/>) instead.</item>
    /// </list>
    /// Anywhere else the cast stays, and an expression with no numeric operand is not marked: <c>a / 2::numeric</c> divides as numeric where <c>a / 2</c> divides
    /// integers, and <c>f(2::numeric)</c> may call another function than <c>f(2)</c>.
    /// </summary>
    private static JsonNode FoldNumericCasts(JsonObject node, Func<string, string?>? columnBaseType)
    {
        if (node["A_Expr"] is not JsonObject body)
        {
            return node;
        }

        var kind = body["kind"]?.GetValue<string>();
        var name = body["name"] is JsonArray names ? OperatorName(names) : null;
        switch (kind)
        {
            case "AEXPR_OP" when name is not null && ComparisonOperators.Contains(name):
            case "AEXPR_DISTINCT" or "AEXPR_NOT_DISTINCT":
                FoldInPlace(body, "lexpr", columnBaseType);
                FoldInPlace(body, "rexpr", columnBaseType);
                break;
            case "AEXPR_OP" when name is not null && ArithmeticOperators.Contains(name):
            case "AEXPR_NULLIF":
                if (IsNumericOperand(body["lexpr"], columnBaseType) || IsNumericOperand(body["rexpr"], columnBaseType))
                {
                    FoldInPlace(body, "lexpr", columnBaseType);
                    FoldInPlace(body, "rexpr", columnBaseType);
                    body[NumericMarker] = true;
                }

                break;
            case "AEXPR_OP_ANY" or "AEXPR_OP_ALL" when name is not null && ComparisonOperators.Contains(name):
                FoldInPlace(body, "lexpr", columnBaseType);
                FoldArrayInPlace(body, "rexpr");
                break;
        }

        return node;
    }

    /// <summary>The arguments of <c>COALESCE</c>, <c>GREATEST</c>, or <c>LEAST</c>, which meet in one type, as an operator's operands do.</summary>
    private static JsonNode FoldNumericCastsAmong(JsonObject node, JsonObject body, Func<string, string?>? columnBaseType)
    {
        if (body["args"] is JsonArray arguments && arguments.Any(argument => IsNumericOperand(argument, columnBaseType)))
        {
            for (var index = 0; index < arguments.Count; index++)
            {
                if (FoldedOperand(arguments[index], columnBaseType) is { } folded)
                {
                    arguments[index] = folded;
                }
            }

            body[NumericMarker] = true;
        }

        return node;
    }

    /// <summary>The results of a <c>CASE</c>, which meet in one type as <c>COALESCE</c>'s arguments do.</summary>
    private static JsonNode FoldNumericCastsInCase(JsonObject node, JsonObject body, Func<string, string?>? columnBaseType)
    {
        var whens = (body["args"] as JsonArray)?.Select(static item => item?["CaseWhen"] as JsonObject).OfType<JsonObject>().ToArray() ?? [];
        var results = whens.Select(static when => when["result"]).Append(body["defresult"]);
        if (results.Any(result => IsNumericOperand(result, columnBaseType)))
        {
            foreach (var when in whens)
            {
                FoldInPlace(when, "result", columnBaseType);
            }

            FoldInPlace(body, "defresult", columnBaseType);
            body[NumericMarker] = true;
        }

        return node;
    }

    /// <summary>Replaces <paramref name="container"/>'s <paramref name="property"/> with its folded form; a node is replaced only when it changes, as a node keeps one parent.</summary>
    private static void FoldInPlace(JsonObject container, string property, Func<string, string?>? columnBaseType)
    {
        if (FoldedOperand(container[property], columnBaseType) is { } folded)
        {
            container[property] = folded;
        }
    }

    /// <summary>
    /// The operand without a numeric cast PostgreSQL adds itself: the integer constant of <c>(2)::numeric</c>, or the column of <c>(a)::numeric</c> when the column
    /// is an integer or (a domain over) numeric; null when it has no such cast.
    /// </summary>
    private static JsonNode? FoldedOperand(JsonNode? node, Func<string, string?>? columnBaseType)
    {
        if (NumericCastArgument(node) is not { } argument)
        {
            return null;
        }

        if (argument["A_Const"]?["ival"] is not null)
        {
            return argument.DeepClone();
        }

        // An integer column is cast to meet a numeric operand; a domain over numeric is cast to the numeric it is over, which leaves its value as it is.
        return argument["ColumnRef"]?["fields"] is JsonArray fields
            && ColumnOf(fields) is { } column
            && columnBaseType?.Invoke(column) is { } type
            && (IsIntegerTypeName(type) || IsNumericTypeName(type))
                ? argument.DeepClone()
                : null;
    }

    /// <summary>The argument of a cast to plain <c>numeric</c> (no modifiers, not an array), or null.</summary>
    private static JsonObject? NumericCastArgument(JsonNode? node)
        => node?["TypeCast"] is JsonObject cast
            && cast["typeName"] is JsonObject typeName
            && typeName["typmods"] is null
            && typeName["arrayBounds"] is null
            && typeName["names"] is JsonArray { Count: 1 } names
            && StringValue(names[0]) == "numeric"
                ? cast["arg"] as JsonObject
                : null;

    /// <summary>An array compared with <c>ANY</c>/<c>ALL</c>: each element's integer constant cast folded, and <c>(ARRAY[1, 2])::numeric[]</c>'s.</summary>
    private static void FoldArrayInPlace(JsonObject container, string property)
    {
        if (container[property]?["TypeCast"] is JsonObject cast
            && cast["typeName"] is JsonObject typeName
            && typeName["typmods"] is null
            && typeName["arrayBounds"] is not null
            && typeName["names"] is JsonArray { Count: 1 } names
            && StringValue(names[0]) == "numeric"
            && cast["arg"]?["A_ArrayExpr"]?["elements"] is JsonArray castElements
            && castElements.All(static element => element?["A_Const"]?["ival"] is not null || NumericCastArgument(element)?["A_Const"]?["ival"] is not null))
        {
            container[property] = cast["arg"]!.DeepClone();
        }

        if (container[property]?["A_ArrayExpr"]?["elements"] is JsonArray elements)
        {
            for (var index = 0; index < elements.Count; index++)
            {
                if (NumericCastArgument(elements[index]) is { } argument && argument["A_Const"]?["ival"] is not null)
                {
                    elements[index] = argument.DeepClone();
                }
            }
        }
    }

    /// <summary>
    /// Whether an operand is numeric: a cast to numeric, a decimal constant, a numeric column, or an expression the folds marked numeric. An operand whose type is not
    /// known is not numeric, so the casts around it stay.
    /// </summary>
    private static bool IsNumericOperand(JsonNode? node, Func<string, string?>? columnBaseType)
    {
        if (node is null)
        {
            return false;
        }

        if (node["TypeCast"] is JsonObject cast)
        {
            return cast["typeName"] is JsonObject typeName
                && typeName["arrayBounds"] is null
                && typeName["names"] is JsonArray { Count: >= 1 } typeNames
                && IsNumericTypeName(StringValue(typeNames[^1]));
        }

        if (node["A_Const"]?["fval"] is not null)
        {
            return true;
        }

        if (node["ColumnRef"]?["fields"] is JsonArray fields)
        {
            return ColumnOf(fields) is { } column && IsNumericTypeName(columnBaseType?.Invoke(column));
        }

        var expression = node["A_Expr"] ?? node["CoalesceExpr"] ?? node["MinMaxExpr"] ?? node["CaseExpr"];
        return expression?[NumericMarker] is not null;
    }

    /// <summary><c>numeric</c> or <c>decimal</c>, with or without <c>pg_catalog.</c> and modifiers.</summary>
    private static bool IsNumericTypeName(string? typeName)
        => BareTypeName(typeName) is "numeric" or "decimal";

    /// <summary>An integer type, which PostgreSQL casts to numeric to meet a numeric operand.</summary>
    private static bool IsIntegerTypeName(string? typeName)
        => BareTypeName(typeName) is "int2" or "int4" or "int8" or "smallint" or "integer" or "int" or "bigint";

    private static string? BareTypeName(string? typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return null;
        }

        var name = typeName.Trim();
        var parenthesis = name.IndexOf('(', StringComparison.Ordinal);
        if (parenthesis >= 0)
        {
            name = name[..parenthesis].Trim();
        }

        return name.StartsWith("pg_catalog.", StringComparison.Ordinal) ? name["pg_catalog.".Length..] : name;
    }

    /// <summary>The column named by <c>NEW.col</c>/<c>OLD.col</c> (a trigger) or a bare <c>col</c> (a generated column's expression), else null.</summary>
    private static string? ColumnOf(JsonArray fields)
        => fields.Count switch
        {
            1 => StringValue(fields[0]),
            2 when StringValue(fields[0]) is "new" or "old" => StringValue(fields[1]),
            _ => null,
        };

    private static JsonNode FlattenBoolExpression(JsonObject node, JsonObject body)
    {
        var operation = body["boolop"]?.GetValue<string>();
        if (operation is not ("AND_EXPR" or "OR_EXPR") || body["args"] is not JsonArray arguments)
        {
            return node;
        }

        var flattened = new JsonArray();
        foreach (var argument in arguments)
        {
            if (argument?["BoolExpr"] is JsonObject nested
                && nested["boolop"]?.GetValue<string>() == operation
                && nested["args"] is JsonArray nestedArguments)
            {
                foreach (var inner in nestedArguments)
                {
                    flattened.Add(inner?.DeepClone());
                }
            }
            else
            {
                flattened.Add(argument?.DeepClone());
            }
        }

        body["args"] = flattened;
        return node;
    }

    /// <summary>PostgreSQL prints a name on the search path without its schema (<c>pg_catalog.lower(x)</c> is <c>lower(x)</c>).</summary>
    private static JsonNode StripSearchPathSchema(JsonObject node, JsonObject body, string namesProperty)
    {
        if (body[namesProperty] is JsonArray { Count: >= 2 } names && StringValue(names[0]) is { } schema && SearchPathSchemas.Contains(schema))
        {
            names.RemoveAt(0);
        }

        return node;
    }

    private static bool TryGetPair(JsonNode? list, out JsonNode low, out JsonNode high)
    {
        low = high = null!;
        if (list?["List"]?["items"] is JsonArray { Count: 2 } items && items[0] is { } first && items[1] is { } second)
        {
            low = first;
            high = second;
            return true;
        }

        return false;
    }

    private static JsonObject Comparison(string op, JsonNode left, JsonNode right)
        => new()
        {
            ["A_Expr"] = new JsonObject
            {
                ["kind"] = "AEXPR_OP",
                ["name"] = new JsonArray(new JsonObject { ["String"] = new JsonObject { ["sval"] = op } }),
                ["lexpr"] = left,
                ["rexpr"] = right,
            },
        };

    private static string? OperatorName(JsonArray name) => name.Count == 1 ? StringValue(name[0]) : null;

    private static string? StringValue(JsonNode? node) => node?["String"]?["sval"]?.GetValue<string>();

    /// <summary>Writes a deterministic form: object properties in ordinal order, arrays in their order.</summary>
    private static void Write(StringBuilder builder, JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                builder.Append('{');
                var first = true;
                foreach (var (key, value) in obj.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
                {
                    if (!first)
                    {
                        builder.Append(',');
                    }

                    first = false;
                    builder.Append(key).Append(':');
                    Write(builder, value);
                }

                builder.Append('}');
                break;
            case JsonArray array:
                builder.Append('[');
                for (var index = 0; index < array.Count; index++)
                {
                    if (index > 0)
                    {
                        builder.Append(',');
                    }

                    Write(builder, array[index]);
                }

                builder.Append(']');
                break;
            case null:
                builder.Append("null");
                break;
            default:
                builder.Append(node.ToJsonString());
                break;
        }
    }
}

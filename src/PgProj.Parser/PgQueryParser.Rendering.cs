using System.Globalization;
using System.Text.Json;

namespace PgProj.Parser;

public sealed partial class PgQueryParser
{
    /// <summary>Internal rather than private so <see cref="TypeStatementReader"/> can use it as a fallback for a domain's DEFAULT/CHECK text (G-77).</summary>
    internal static string? TryRenderSqlFragment(JsonElement element)
    {
        var rendered = RenderSqlFragment(element).Trim();
        return string.IsNullOrWhiteSpace(rendered) ? null : rendered;
    }

    private static string RenderSqlFragment(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return element.GetString() ?? string.Empty;
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
                return element.ToString();
            case JsonValueKind.Array:
                return string.Join(", ", element.EnumerateArray().Select(RenderSqlFragment).Where(static value => !string.IsNullOrWhiteSpace(value)));
            case JsonValueKind.Object:
                return RenderSqlObject(element);
            default:
                return string.Empty;
        }
    }

    private static string RenderSqlObject(JsonElement element)
    {
        if (TryGetDirectProperty(element, "A_Expr", out var aExpr))
        {
            return RenderAExpr(aExpr);
        }

        if (TryGetDirectProperty(element, "BoolExpr", out var boolExpr))
        {
            return RenderBoolExpr(boolExpr);
        }

        if (TryGetDirectProperty(element, "ColumnRef", out var columnRef))
        {
            return RenderQuotedName(columnRef, "fields", SqlIdentifiers.QuoteName) ?? string.Empty;
        }

        if (TryGetDirectProperty(element, "A_Const", out var aConst))
        {
            return RenderAConst(aConst);
        }

        // pg_query omits a zero from its JSON, so the integer 0 arrives as {"Integer": {}} and used to render as the
        // text "{}" (MINVALUE 0 became MINVALUE {}) (G-57).
        if (TryGetDirectProperty(element, "Integer", out var integerNode))
        {
            return TryGetDirectProperty(integerNode, "ival", out var integerValue) && integerValue.ValueKind == JsonValueKind.Number
                ? integerValue.ToString()
                : "0";
        }

        if (TryGetDirectProperty(element, "TypeCast", out var typeCast))
        {
            return RenderTypeCast(typeCast);
        }

        if (TryGetDirectProperty(element, "FuncCall", out var funcCall))
        {
            return RenderFuncCall(funcCall);
        }

        if (TryGetDirectProperty(element, "NullTest", out var nullTest))
        {
            return RenderNullTest(nullTest);
        }

        if (RenderOtherExpression(element) is { } other)
        {
            return other;
        }

        if (TryGetDirectProperty(element, "SubLink", out _))
        {
            return element.GetRawText();
        }

        if (TryGetQualifiedName(element, "names") is { Length: > 0 } qualifiedName)
        {
            return qualifiedName;
        }

        if (TryGetQualifiedName(element, "fields") is { Length: > 0 } fieldName)
        {
            return fieldName;
        }

        if (TryGetStringPropertyRecursive(element, "sval") is { Length: > 0 } stringValue)
        {
            return stringValue;
        }

        if (TryGetStringPropertyRecursive(element, "str") is { Length: > 0 } strValue)
        {
            return strValue;
        }

        if (TryGetStringPropertyRecursive(element, "name") is { Length: > 0 } nameValue)
        {
            return nameValue;
        }

        var nestedValues = element.EnumerateObject()
            .Select(property => RenderSqlFragment(property.Value))
            .Where(static value => !string.IsNullOrWhiteSpace(value))
            .ToArray();

        return nestedValues.Length == 0
            ? element.GetRawText()
            : string.Join(' ', nestedValues);
    }

    private static string RenderAConst(JsonElement aConst)
    {
        if (TryGetDirectProperty(aConst, "isnull", out _))
        {
            return "NULL";
        }

        if (TryGetDirectProperty(aConst, "ival", out var ival))
        {
            return TryGetDirectProperty(ival, "ival", out var innerValue) && innerValue.ValueKind == JsonValueKind.Number
                ? innerValue.ToString()
                : "0";
        }

        if (TryGetDirectProperty(aConst, "fval", out var fval))
        {
            return TryGetDirectStringProperty(fval, "fval") ?? string.Empty;
        }

        if (TryGetDirectProperty(aConst, "boolval", out var boolval))
        {
            return TryGetDirectProperty(boolval, "boolval", out var innerBool) && innerBool.ValueKind == JsonValueKind.True
                ? "true"
                : "false";
        }

        if (TryGetDirectProperty(aConst, "bsval", out var bsval) && TryGetDirectStringProperty(bsval, "bsval") is { Length: > 1 } bits)
        {
            return $"{char.ToUpperInvariant(bits[0])}'{bits[1..]}'";
        }

        if (TryGetDirectProperty(aConst, "sval", out var sval))
        {
            var text = TryGetDirectStringProperty(sval, "sval") ?? string.Empty;
            return "'" + text.Replace("'", "''", StringComparison.Ordinal) + "'";
        }

        return string.Empty;
    }

    /// <summary>
    /// The dotted name in <paramref name="propertyName"/> written so PostgreSQL reads it back as the same identifiers (G-70): the parser's
    /// strings have lost their quotes, so a part with a capital, or that is otherwise not plain, is quoted again. <c>*</c> (<c>old.*</c>) is kept.
    /// </summary>
    private static string? RenderQuotedName(JsonElement element, string propertyName, Func<string, string> quote)
    {
        if (!TryGetDirectProperty(element, propertyName, out var nameElement) || nameElement.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (var part in nameElement.EnumerateArray())
        {
            if (TryGetDirectProperty(part, "A_Star", out _))
            {
                parts.Add("*");
                continue;
            }

            var namePart = TryGetStringPropertyRecursive(part, "sval")
                ?? TryGetStringPropertyRecursive(part, "str")
                ?? (part.ValueKind == JsonValueKind.String ? part.GetString() : null);
            if (!string.IsNullOrWhiteSpace(namePart))
            {
                parts.Add(quote(namePart));
            }
        }

        return parts.Count == 0 ? null : string.Join('.', parts);
    }

    private static string? TryRenderDirectSqlProperty(JsonElement element, string propertyName)
    {
        if (!TryGetDirectProperty(element, propertyName, out var result))
        {
            return null;
        }

        return TryRenderSqlFragment(result);
    }

    private static bool IsScalarJsonValue(JsonElement element)
        => element.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False;
}

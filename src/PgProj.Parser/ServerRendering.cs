using System.Text;
using System.Text.Json;

namespace PgProj.Parser;

/// <summary>What a rendering compared by <see cref="ServerRendering"/> is, which decides how it is parsed.</summary>
public enum ServerRenderingKind
{
    /// <summary>An expression (<c>pg_get_expr</c>, an index key).</summary>
    Expression,

    /// <summary>A whole statement (a view's query, a rule).</summary>
    Statement,

    /// <summary>A routine's SQL-standard body: <c>BEGIN ATOMIC ... END</c> or <c>RETURN ...</c>.</summary>
    RoutineBody,

    /// <summary>A partition key (<c>pg_get_partkeydef</c>): <c>LIST (...)</c>.</summary>
    PartitionKey,
}

/// <summary>
/// Compares two renderings PostgreSQL made of what the database has and what the project says (G-446). PostgreSQL stores how <c>AND</c>s nest in an <c>AND</c>, and
/// <c>OR</c>s in an <c>OR</c>, and prints it, but its printed form does not always read back with the same nesting: a <c>BETWEEN</c> between other conditions, or a
/// comparison of rows, differs after <c>init</c> or a dump and restore. Both operators are associative, so that nesting is not a difference.
/// </summary>
/// <remarks>
/// Renderings that are not the same text are the same only when their syntax trees are, with that nesting flattened and nothing else folded: the operands and their
/// order, and an <c>OR</c> inside an <c>AND</c>, still count. Text that does not parse is compared as text.
/// </remarks>
public static class ServerRendering
{
    public static bool Same(string? one, string? other, ServerRenderingKind kind = ServerRenderingKind.Expression)
    {
        if (string.Equals(one, other, StringComparison.Ordinal))
        {
            return true;
        }

        return one is not null && other is not null
            && HasNesting(one, other)
            && LargeStack.Run(() => CanonicalTree(one, kind) is { } tree && string.Equals(tree, CanonicalTree(other, kind), StringComparison.Ordinal));
    }

    /// <summary><paramref name="oldRendering"/> when the two are the <see cref="Same"/>, else <paramref name="newRendering"/>: what to compare as text with the old one.</summary>
    public static string? Align(string? oldRendering, string? newRendering, ServerRenderingKind kind = ServerRenderingKind.Expression)
        => Same(oldRendering, newRendering, kind) ? oldRendering : newRendering;

    /// <summary>As <see cref="Align(string?, string?, ServerRenderingKind)"/> where any of the old expressions may be the new one's (a set of expressions).</summary>
    public static string? AlignToAny(IReadOnlyCollection<string?> oldRenderings, string? newRendering)
        => oldRenderings.Contains(newRendering, StringComparer.Ordinal)
            ? newRendering
            : oldRenderings.FirstOrDefault(old => Same(old, newRendering)) ?? newRendering;

    /// <summary>Nesting needs two operators of a kind, on both sides: without them the texts differ in something else, and are not parsed.</summary>
    private static bool HasNesting(string one, string other)
        => (HasTwo(one, "AND") && HasTwo(other, "AND")) || (HasTwo(one, "OR") && HasTwo(other, "OR"));

    private static bool HasTwo(string text, string keyword)
    {
        var first = text.IndexOf(keyword, StringComparison.Ordinal);
        return first >= 0 && text.IndexOf(keyword, first + keyword.Length, StringComparison.Ordinal) >= 0;
    }

    private static string? CanonicalTree(string rendering, ServerRenderingKind kind)
    {
        var sql = kind switch
        {
            ServerRenderingKind.Statement => rendering,
            ServerRenderingKind.RoutineBody => "CREATE FUNCTION f() RETURNS void LANGUAGE sql " + rendering,
            ServerRenderingKind.PartitionKey => "CREATE TABLE t () PARTITION BY " + rendering,
            _ => "SELECT " + rendering,
        };
        if (PgQueryParser.TryParseStatementsJson(sql) is not { } json)
        {
            return null;
        }

        using var document = PgQueryJson.Parse(json);
        var builder = new StringBuilder();
        Write(builder, document.RootElement);
        return builder.ToString();
    }

    private static void Write(StringBuilder builder, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                builder.Append('{');
                foreach (var property in element.EnumerateObject())
                {
                    if (TriggerWhenConditionCanonicalizer.IsPositionKey(property.Name))
                    {
                        continue;
                    }

                    builder.Append(property.Name).Append(':');
                    if (property.NameEquals("BoolExpr") && TryReadAndOr(property.Value, out var operation, out var arguments))
                    {
                        builder.Append(operation).Append('[');
                        WriteOperands(builder, operation, arguments);
                        builder.Append(']');
                    }
                    else
                    {
                        Write(builder, property.Value);
                    }

                    builder.Append(',');
                }

                builder.Append('}');
                break;
            case JsonValueKind.Array:
                builder.Append('[');
                foreach (var item in element.EnumerateArray())
                {
                    Write(builder, item);
                    builder.Append(',');
                }

                builder.Append(']');
                break;
            default:
                builder.Append(element.GetRawText());
                break;
        }
    }

    /// <summary>The operands in order, those of a nested expression with the same operator in its place.</summary>
    private static void WriteOperands(StringBuilder builder, string operation, JsonElement arguments)
    {
        foreach (var argument in arguments.EnumerateArray())
        {
            if (argument.TryGetProperty("BoolExpr", out var nested)
                && TryReadAndOr(nested, out var nestedOperation, out var nestedArguments)
                && nestedOperation == operation)
            {
                WriteOperands(builder, operation, nestedArguments);
            }
            else
            {
                Write(builder, argument);
                builder.Append(',');
            }
        }
    }

    private static bool TryReadAndOr(JsonElement body, out string operation, out JsonElement arguments)
    {
        operation = body.TryGetProperty("boolop", out var boolop) ? boolop.GetString() ?? string.Empty : string.Empty;
        arguments = default;
        return operation is "AND_EXPR" or "OR_EXPR" && body.TryGetProperty("args", out arguments) && arguments.ValueKind == JsonValueKind.Array;
    }
}

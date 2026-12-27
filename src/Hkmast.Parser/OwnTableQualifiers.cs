using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Hkmast.Parser;

/// <summary>
/// A column in an expression of a table's own may be named with the table, or with its schema and the table (<c>CHECK (t.a &gt; 0)</c>,
/// <c>CREATE INDEX ON t (lower(public.t.b))</c>), and PostgreSQL stores it without them: the table is the only one the expression can read (G-457; checked on
/// PostgreSQL 14 and 18 for a CHECK, an index's key expressions and predicate, an exclusion constraint's <c>WHERE</c>, a policy, a generated column, a partition
/// key, extended statistics, and, on 18, a publication's row filter; a trigger's <c>WHEN</c> and a <c>DEFAULT</c> refuse it). So the comparison forms drop
/// them: <see cref="Apply"/> rewrites those expressions' trees before any semantic pass, and <see cref="StripText"/> gives the text a server rendering adds to a
/// copy of the table, whose name differs. What is deployed is the expression as written.
/// </summary>
public static class OwnTableQualifiers
{
    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The trees with each expression of a table's own rewritten by <see cref="StripTree"/>; the same list when none names its table.</summary>
    public static IReadOnlyList<SqlSyntaxTree> Apply(IReadOnlyList<SqlSyntaxTree> trees)
    {
        ArgumentNullException.ThrowIfNull(trees);

        var result = new List<SqlSyntaxTree>(trees.Count);
        var changed = false;
        foreach (var tree in trees)
        {
            var nodes = tree.Nodes.Select(Rewrite).ToArray();
            if (nodes.Where((node, index) => !ReferenceEquals(node, tree.Nodes[index])).Any())
            {
                changed = true;
                result.Add(tree with { Nodes = nodes });
            }
            else
            {
                result.Add(tree);
            }
        }

        return changed ? result : trees;
    }

    /// <summary>
    /// <paramref name="astJson"/> (pg_query's tree of an expression) with each column reference named with <paramref name="tableName"/> (<c>t.a</c>), or with
    /// <paramref name="schemaName"/> and it (<c>s.t.a</c>), named by its column alone; the same string when there is none. A name is compared as pg_query gives it,
    /// folded unless quoted. <c>t.*</c> is left alone.
    /// </summary>
    public static string? StripTree(string? astJson, string? schemaName, string? tableName)
    {
        if (string.IsNullOrWhiteSpace(astJson) || string.IsNullOrEmpty(tableName) || !astJson.Contains("ColumnRef", StringComparison.Ordinal))
        {
            return astJson;
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(astJson, documentOptions: PgQueryJson.DocumentOptions);
        }
        catch (JsonException)
        {
            return astJson;
        }

        return root is not null && StripIn(root, schemaName, tableName) ? root.ToJsonString(Relaxed) : astJson;
    }

    /// <summary>
    /// <paramref name="expression"/> (SQL text) with the qualifiers <see cref="StripTree"/> drops cut out of the text (<c>t.a &gt; 0</c> as <c>a &gt; 0</c>), for a
    /// rendering on a copy of the table; the same text when there is none, or when it does not parse as an expression.
    /// </summary>
    public static string StripText(string expression, string? schemaName, string? tableName)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (string.IsNullOrEmpty(tableName) || !expression.Contains(tableName, StringComparison.OrdinalIgnoreCase))
        {
            return expression;
        }

        const string Prefix = "SELECT ";
        var sql = Prefix + expression;
        if (PgQueryParser.TryParseStatementsJson(sql) is not { } json)
        {
            return expression;
        }

        var cuts = new List<(int Start, int End)>();
        try
        {
            using var document = PgQueryJson.Parse(json);
            CollectCuts(document.RootElement, sql, schemaName, tableName, cuts);
        }
        catch (JsonException)
        {
            return expression;
        }

        if (cuts.Count == 0)
        {
            return expression;
        }

        var text = new System.Text.StringBuilder(sql);
        foreach (var (start, end) in cuts.Distinct().OrderByDescending(static cut => cut.Start))
        {
            text.Remove(start, end - start);
        }

        return text.ToString(Prefix.Length, text.Length - Prefix.Length);
    }

    /// <summary>
    /// A constraint, index, or statistics object with its table's name dropped from its expressions, in their trees and their texts, so that it can be put on
    /// another table (<c>LIKE</c>, G-497); the same node when none names it.
    /// </summary>
    internal static T StripNode<T>(T node)
        where T : SqlNode
    {
        var stripped = Rewrite(node);
        if (ReferenceEquals(stripped, node))
        {
            return node;
        }

        return (T)(stripped switch
        {
            ConstraintNode constraint => constraint with
            {
                RawCheckExpression = Text(constraint.RawCheckExpression, constraint.SchemaName, constraint.TableName),
                RawExclusionPredicateExpression = Text(constraint.RawExclusionPredicateExpression, constraint.SchemaName, constraint.TableName),
                ExclusionElements = [.. constraint.ExclusionElements.Select(element => element with { RawExpression = Text(element.RawExpression, constraint.SchemaName, constraint.TableName) })],
            },
            IndexNode index => index with
            {
                RawPredicateExpression = Text(index.RawPredicateExpression, index.SchemaName, index.TableName),
                KeyElements = [.. index.KeyElements.Select(element => element with { RawExpression = Text(element.RawExpression, index.SchemaName, index.TableName) })],
            },
            StatisticsNode statistics => statistics with
            {
                Elements = [.. statistics.Elements.Select(element => element with { RawExpression = Text(element.RawExpression, statistics.TableSchemaName, statistics.TableName) })],
            },
            ColumnNode column => column with { GeneratedExpression = Text(column.GeneratedExpression, column.SchemaName, column.TableName) },
            _ => stripped,
        });

        static string? Text(string? expression, string? schemaName, string? tableName) => expression is null ? null : StripText(expression, schemaName, tableName);
    }

    private static SqlNode Rewrite(SqlNode node)
    {
        switch (node)
        {
            case ConstraintNode constraint:
            {
                var (schema, table) = (constraint.SchemaName, constraint.TableName);
                var check = StripTree(constraint.CheckExpressionAst, schema, table);
                var predicate = StripTree(constraint.ExclusionPredicateAst, schema, table);
                var elements = Each(constraint.ExclusionElements, element => StripTree(element.ExpressionAst, schema, table) is var ast && !ReferenceEquals(ast, element.ExpressionAst) ? element with { ExpressionAst = ast } : element);
                return ReferenceEquals(check, constraint.CheckExpressionAst) && ReferenceEquals(predicate, constraint.ExclusionPredicateAst) && ReferenceEquals(elements, constraint.ExclusionElements)
                    ? node
                    : constraint with { CheckExpressionAst = check, ExclusionPredicateAst = predicate, ExclusionElements = elements };
            }

            case IndexNode index:
            {
                var (schema, table) = (index.SchemaName, index.TableName);
                var predicate = StripTree(index.PredicateAst, schema, table);
                var elements = Each(index.KeyElements, element => StripTree(element.ExpressionAst, schema, table) is var ast && !ReferenceEquals(ast, element.ExpressionAst) ? element with { ExpressionAst = ast } : element);
                return ReferenceEquals(predicate, index.PredicateAst) && ReferenceEquals(elements, index.KeyElements) ? node : index with { PredicateAst = predicate, KeyElements = elements };
            }

            case PolicyNode policy:
            {
                var (schema, table) = (policy.SchemaName, policy.TableName);
                var usingAst = StripTree(policy.UsingExpressionAst, schema, table);
                var withCheck = StripTree(policy.WithCheckExpressionAst, schema, table);
                return ReferenceEquals(usingAst, policy.UsingExpressionAst) && ReferenceEquals(withCheck, policy.WithCheckExpressionAst)
                    ? node
                    : policy with { UsingExpressionAst = usingAst, WithCheckExpressionAst = withCheck };
            }

            case StatisticsNode statistics:
            {
                var elements = Each(statistics.Elements, element => StripTree(element.ExpressionAst, statistics.TableSchemaName, statistics.TableName) is var ast && !ReferenceEquals(ast, element.ExpressionAst) ? element with { ExpressionAst = ast } : element);
                return ReferenceEquals(elements, statistics.Elements) ? node : statistics with { Elements = elements };
            }

            case PublicationNode publication:
            {
                var tables = Each(publication.Tables, table => StripTree(table.FilterAst, table.SchemaName, table.TableName) is var ast && !ReferenceEquals(ast, table.FilterAst) ? table with { FilterAst = ast } : table);
                return ReferenceEquals(tables, publication.Tables) ? node : publication with { Tables = tables };
            }

            case TableNode table:
            {
                var columns = Each(table.Columns, column => Generated(column, table.SchemaName, table.Name));
                var key = Each(table.PartitionKeyElements, element =>
                {
                    var elementAst = StripTree(element.ElementAst, table.SchemaName, table.Name);
                    var expressionAst = StripTree(element.ExpressionAst, table.SchemaName, table.Name);
                    return ReferenceEquals(elementAst, element.ElementAst) && ReferenceEquals(expressionAst, element.ExpressionAst)
                        ? element
                        : element with { ElementAst = elementAst, ExpressionAst = expressionAst };
                });
                return ReferenceEquals(columns, table.Columns) && ReferenceEquals(key, table.PartitionKeyElements) ? node : table with { Columns = columns, PartitionKeyElements = key };
            }

            case ColumnNode column:
                return Generated(column, column.SchemaName, column.TableName);

            default:
                return node;
        }
    }

    private static ColumnNode Generated(ColumnNode column, string? schemaName, string? tableName)
        => StripTree(column.GeneratedExpressionAst, schemaName, tableName) is var ast && !ReferenceEquals(ast, column.GeneratedExpressionAst)
            ? column with { GeneratedExpressionAst = ast }
            : column;

    /// <summary>The list with <paramref name="rewrite"/> applied to each item; the same list when no item changes.</summary>
    private static IReadOnlyList<T> Each<T>(IReadOnlyList<T> items, Func<T, T> rewrite)
        where T : class
    {
        T[]? rewritten = null;
        for (var index = 0; index < items.Count; index++)
        {
            var item = rewrite(items[index]);
            if (!ReferenceEquals(item, items[index]))
            {
                rewritten ??= items.ToArray();
                rewritten[index] = item;
            }
        }

        return rewritten ?? items;
    }

    private static bool StripIn(JsonNode node, string? schemaName, string tableName)
    {
        var changed = false;
        switch (node)
        {
            case JsonArray array:
                foreach (var item in array)
                {
                    changed |= item is not null && StripIn(item, schemaName, tableName);
                }

                break;
            case JsonObject obj:
                if (obj["ColumnRef"] is JsonObject columnRef && columnRef["fields"] is JsonArray fields && QualifierLength(fields, schemaName, tableName) is > 0 and var length)
                {
                    for (var index = 0; index < length; index++)
                    {
                        fields.RemoveAt(0);
                    }

                    changed = true;
                }

                foreach (var (_, value) in obj.ToArray())
                {
                    changed |= value is not null && StripIn(value, schemaName, tableName);
                }

                break;
        }

        return changed;
    }

    /// <summary>How many leading fields of a column reference name its own table: 1 (<c>t.a</c>), 2 (<c>s.t.a</c>), or 0.</summary>
    private static int QualifierLength(JsonArray fields, string? schemaName, string tableName)
    {
        var names = fields.Select(static field => field?["String"]?["sval"]?.GetValue<string>()).ToArray();
        if (names.Length < 2 || names[^1] is null)
        {
            return 0;
        }

        if (names.Length == 2 && string.Equals(names[0], tableName, StringComparison.Ordinal))
        {
            return 1;
        }

        return names.Length == 3
            && string.Equals(names[1], tableName, StringComparison.Ordinal)
            && string.Equals(names[0], schemaName ?? "public", StringComparison.Ordinal)
            ? 2
            : 0;
    }

    private static void CollectCuts(JsonElement element, string sql, string? schemaName, string tableName, List<(int Start, int End)> cuts)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    CollectCuts(item, sql, schemaName, tableName, cuts);
                }

                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name == "ColumnRef"
                        && property.Value.TryGetProperty("fields", out var fields)
                        && property.Value.TryGetProperty("location", out var location)
                        && location.TryGetInt32(out var start)
                        && QualifierLength((JsonArray)JsonNode.Parse(fields.GetRawText())!, schemaName, tableName) is > 0 and var length
                        && FieldStart(sql, start, length) is { } end)
                    {
                        cuts.Add((start, end));
                    }

                    CollectCuts(property.Value, sql, schemaName, tableName, cuts);
                }

                break;
        }
    }

    /// <summary>Where the field after <paramref name="skip"/> names and their dots begins, reading from <paramref name="start"/>; null when the text is not that.</summary>
    private static int? FieldStart(string sql, int start, int skip)
    {
        var position = start;
        for (var name = 0; name < skip; name++)
        {
            if (position >= sql.Length)
            {
                return null;
            }

            if (sql[position] == '"')
            {
                position++;
                while (position < sql.Length && !(sql[position] == '"' && (position + 1 >= sql.Length || sql[position + 1] != '"')))
                {
                    position += sql[position] == '"' ? 2 : 1;
                }

                position++;
            }
            else
            {
                var begin = position;
                while (position < sql.Length && (char.IsLetterOrDigit(sql[position]) || sql[position] is '_' or '$'))
                {
                    position++;
                }

                if (position == begin)
                {
                    return null;
                }
            }

            position = SkipSpace(sql, position);
            if (position >= sql.Length || sql[position] != '.')
            {
                return null;
            }

            position = SkipSpace(sql, position + 1);
        }

        return position <= sql.Length ? position : null;
    }

    private static int SkipSpace(string sql, int position)
    {
        while (position < sql.Length && char.IsWhiteSpace(sql[position]))
        {
            position++;
        }

        return position;
    }
}

using System.Text.Json;
using System.Text.Json.Nodes;

namespace PgProj.Parser.Tests;

/// <summary>
/// G-390: the text pgproj rebuilds from an expression's tree (when the author's own text cannot be read) must parse back to the same tree.
/// <c>x IN (1, 2)</c> used to be rebuilt as <c>x = 1, 2</c>, which PostgreSQL rejects. Each expression is parsed, rebuilt, and parsed again.
/// </summary>
[TestClass]
public sealed class RenderedExpressionRoundTripTests
{
    [TestMethod]
    [DataRow("x IN (1, 2)")]
    [DataRow("x NOT IN (1, 2)")]
    [DataRow("x IN (1)")]
    [DataRow("x IN ('a', 'b') AND y NOT IN ('c')")]
    [DataRow("(x, y) IN ((1, 2), (3, 4))")]
    [DataRow("x BETWEEN 1 AND 2")]
    [DataRow("x NOT BETWEEN 1 AND 2")]
    [DataRow("x BETWEEN SYMMETRIC 2 AND 1")]
    [DataRow("x NOT BETWEEN SYMMETRIC 2 AND 1")]
    [DataRow("x LIKE 'a%'")]
    [DataRow("x NOT LIKE 'a%'")]
    [DataRow("x LIKE 'a%' ESCAPE '!'")]
    [DataRow("x ILIKE 'a%'")]
    [DataRow("x NOT ILIKE 'a%'")]
    [DataRow("x SIMILAR TO 'a%'")]
    [DataRow("x NOT SIMILAR TO 'a%'")]
    [DataRow("x ~~ 'a%'")]
    [DataRow("x ~ 'a'")]
    [DataRow("x IS DISTINCT FROM y")]
    [DataRow("x IS NOT DISTINCT FROM y")]
    [DataRow("x = ANY (ARRAY[1, 2])")]
    [DataRow("x > ALL (ARRAY[1, 2])")]
    [DataRow("x <> ANY ('{1,2}')")]
    [DataRow("(a, b) = (1, 2)")]
    [DataRow("(a, b) < (1, 2)")]
    [DataRow("ROW(a, b) = ROW(1, 2)")]
    [DataRow("a::int")]
    [DataRow("a::varchar(10)")]
    [DataRow("a::numeric(5,2)")]
    [DataRow("a::text[]")]
    [DataRow("CAST(a AS bigint)")]
    [DataRow("a COLLATE \"C\"")]
    [DataRow("a COLLATE \"C\" = 'x'")]
    [DataRow("CASE WHEN a > 0 THEN 1 ELSE 2 END")]
    [DataRow("CASE a WHEN 1 THEN 'x' WHEN 2 THEN 'y' END")]
    [DataRow("CASE WHEN a > 0 THEN 1 WHEN a < 0 THEN -1 END")]
    [DataRow("COALESCE(a, b, 0)")]
    [DataRow("NULLIF(a, 0)")]
    [DataRow("GREATEST(a, b)")]
    [DataRow("LEAST(a, b)")]
    [DataRow("ARRAY[1, 2, 3]")]
    [DataRow("ARRAY[[1, 2], [3, 4]]")]
    [DataRow("ARRAY[]::int[]")]
    [DataRow("a[1]")]
    [DataRow("a[1:2]")]
    [DataRow("a[1][2]")]
    [DataRow("(ARRAY[1, 2])[1]")]
    [DataRow("(r).f")]
    [DataRow("a AND (b OR c)")]
    [DataRow("(a AND b) OR c")]
    [DataRow("a AND b AND c")]
    [DataRow("NOT (a AND b)")]
    [DataRow("NOT a")]
    [DataRow("NOT (a = 1)")]
    [DataRow("a OR NOT b")]
    [DataRow("(a + b) * c")]
    [DataRow("a + b * c")]
    [DataRow("a - (b - c)")]
    [DataRow("(a / 2::numeric) > 0")]
    [DataRow("-a")]
    [DataRow("-(a + b)")]
    [DataRow("a IS NULL")]
    [DataRow("(a + 1) IS NOT NULL")]
    [DataRow("a IS TRUE")]
    [DataRow("a IS NOT FALSE")]
    [DataRow("a IS UNKNOWN")]
    [DataRow("(a = 1) IS NOT UNKNOWN")]
    [DataRow("a || 'x' || b")]
    [DataRow("a OPERATOR(pg_catalog.+) b")]
    [DataRow("lower(a) = 'x'")]
    [DataRow("count(*) > 1")]
    [DataRow("a = 'it''s'")]
    [DataRow("a = 1.5")]
    [DataRow("a = true")]
    [DataRow("a IS NOT NULL AND b IS NULL")]
    [DataRow("\"Mixed\" = 1")]
    [DataRow("t.\"Mixed\" = 1")]
    [DataRow("current_user = 'x'")]
    [DataRow("a = current_date")]
    [DataRow("x > 0 AND x IN (1, 2) AND (a / 2::numeric) > 0")]
    public void ARebuiltExpressionParsesBackToTheSameTree(string expression)
    {
        var original = ValueOf(expression);

        var rebuilt = PgQueryParser.TryRenderSqlFragment(JsonDocument.Parse(original.ToJsonString()).RootElement);

        Assert.IsNotNull(rebuilt, expression);
        var reparsed = ValueOf(rebuilt);
        Assert.AreEqual(Normalize(original), Normalize(reparsed), $"{expression} was rebuilt as {rebuilt}");
    }

    private static JsonNode ValueOf(string expression)
    {
        var tree = new PgQueryParser().Parse($"SELECT {expression};");
        var root = JsonNode.Parse(tree.RawJsonAst!)!;
        return root["stmts"]![0]!["stmt"]!["SelectStmt"]!["targetList"]![0]!["ResTarget"]!["val"]!.DeepClone();
    }

    /// <summary>The tree as JSON without its positions.</summary>
    private static string Normalize(JsonNode node)
    {
        Strip(node);
        return node.ToJsonString();

        static void Strip(JsonNode? current)
        {
            switch (current)
            {
                case JsonObject obj:
                    foreach (var key in obj.Select(static pair => pair.Key).ToArray())
                    {
                        if (key.EndsWith("location", StringComparison.Ordinal) || key.EndsWith("list_start", StringComparison.Ordinal) || key.EndsWith("list_end", StringComparison.Ordinal))
                        {
                            obj.Remove(key);
                        }
                        else
                        {
                            Strip(obj[key]);
                        }
                    }

                    break;
                case JsonArray array:
                    foreach (var item in array)
                    {
                        Strip(item);
                    }

                    break;
            }
        }
    }
}

namespace PgProj.Parser.Tests;

/// <summary>
/// G-457: a column an expression of a table's own names with the table (<c>t.a</c>) or with its schema and the table (<c>public.t.a</c>) is read without them, as
/// PostgreSQL stores it; the tree for the comparison, the text for a rendering on a copy of the table. A name that is not the table's is left as written.
/// </summary>
[TestClass]
public sealed class OwnTableQualifiersTests
{
    [TestMethod]
    [DataRow("t.a > 0", "public", "t", "a > 0")]
    [DataRow("public.t.a > 0", "public", "t", "a > 0")]
    [DataRow("public.t.a > 0", null, "t", "a > 0")]
    [DataRow("s.t.a > 0 AND t.b <> ''", "s", "t", "a > 0 AND b <> ''")]
    [DataRow("\"T\".a > 0", "public", "T", "a > 0")]
    [DataRow("t . a > 0", "public", "t", "a > 0")]
    [DataRow("lower(t.\"Mixed Name\") = 'x'", "public", "t", "lower(\"Mixed Name\") = 'x'")]
    [DataRow("t.a IN (1, 2) OR t.a IS NULL", "public", "t", "a IN (1, 2) OR a IS NULL")]
    [DataRow("'é' = t.b", "public", "t", "'é' = b")]
    public void TheTablesQualifierIsCutFromTheText(string written, string? schemaName, string tableName, string expected)
    {
        Assert.AreEqual(expected, OwnTableQualifiers.StripText(written, schemaName, tableName));
    }

    [TestMethod]
    [DataRow("a > 0", "t")]
    [DataRow("u.a > 0", "t")]
    [DataRow("other.t.a > 0", "t")]
    [DataRow("\"T\".a > 0", "t")]
    [DataRow("'t.a' = b", "t")]
    [DataRow("t.f(a) > 0", "t")]
    [DataRow("a = 'x'::t.mood", "t")]
    [DataRow("(t.*) IS NOT NULL", "t")]
    public void AnythingElseIsLeftAsWritten(string written, string tableName)
    {
        // Another table, another schema, a differently quoted name, a string, a function or type of a schema with the table's name, and t.* are not its columns.
        Assert.AreEqual(written, OwnTableQualifiers.StripText(written, "public", tableName));
    }

    [TestMethod]
    public void TextThatIsNotAnExpressionIsLeftAsWritten()
    {
        Assert.AreEqual("t.a >", OwnTableQualifiers.StripText("t.a >", "public", "t"));
    }

    [TestMethod]
    public void TheTreeNamesTheColumnAlone()
    {
        var qualified = CheckTree("CREATE TABLE public.t (a int, CONSTRAINT k CHECK (public.t.a > 0 AND t.a < 9));");
        var plain = CheckTree("CREATE TABLE public.t (a int, CONSTRAINT k CHECK (a > 0 AND a < 9));");

        var stripped = OwnTableQualifiers.StripTree(qualified, "public", "t");

        Assert.AreEqual(Fields(plain), Fields(stripped));
        Assert.AreSame(plain, OwnTableQualifiers.StripTree(plain, "public", "t"), "A tree with nothing to drop is returned as it is.");
        Assert.AreSame(qualified, OwnTableQualifiers.StripTree(qualified, "public", "u"));
    }

    [TestMethod]
    public void ApplyRewritesEveryExpressionOfATablesOwnAndNoText()
    {
        var tree = new PgQueryParser().Parse("""
            CREATE TYPE public.st AS ENUM ('x', 'y');
            CREATE TABLE public.t (id int PRIMARY KEY, a int, s public.st, r int4range, g int GENERATED ALWAYS AS (t.a * 2) STORED,
                CONSTRAINT k CHECK (t.a > 0),
                CONSTRAINT x EXCLUDE USING gist (r WITH &&) WHERE (public.t.a > 0));
            CREATE INDEX i ON public.t ((t.a + 1)) WHERE t.a > 0;
            CREATE POLICY p ON public.t USING (t.a = 1) WITH CHECK (t.a = 2);
            CREATE STATISTICS st ON (t.a + 1), s FROM public.t;
            CREATE PUBLICATION pub FOR TABLE public.t WHERE (t.a > 0);
            CREATE TABLE public.pt (a int) PARTITION BY RANGE ((pt.a + 1));
            """);

        var nodes = OwnTableQualifiers.Apply([tree]).Single().Nodes;

        var check = nodes.OfType<ConstraintNode>().Single(static node => node.Name == "k");
        var exclusion = nodes.OfType<ConstraintNode>().Single(static node => node.Name == "x");
        var index = nodes.OfType<IndexNode>().Single();
        var policy = nodes.OfType<PolicyNode>().Single();
        var statistics = nodes.OfType<StatisticsNode>().Single();
        var publication = nodes.OfType<PublicationNode>().Single();
        var table = nodes.OfType<TableNode>().Single(static node => node.Name == "t");
        var partitioned = nodes.OfType<TableNode>().Single(static node => node.Name == "pt");
        string?[] trees =
        [
            check.CheckExpressionAst, exclusion.ExclusionPredicateAst, index.PredicateAst, index.KeyElements.Single().ExpressionAst, policy.UsingExpressionAst,
            policy.WithCheckExpressionAst, statistics.Elements[0].ExpressionAst, publication.Tables.Single().FilterAst,
            table.Columns.Single(static column => column.Name == "g").GeneratedExpressionAst, partitioned.PartitionKeyElements.Single().ElementAst,
        ];
        foreach (var ast in trees)
        {
            Assert.IsNotNull(ast);
            Assert.DoesNotContain("{\"String\":{\"sval\":\"t\"}},", ast, "Each column is named alone.");
            Assert.DoesNotContain("{\"String\":{\"sval\":\"pt\"}},", ast);
        }

        Assert.AreEqual("t.a > 0", check.RawCheckExpression, "The text deployed is as written.");
        Assert.AreEqual("t.a > 0", index.RawPredicateExpression);
    }

    [TestMethod]
    public void ApplyReturnsTheSameTreesWhenNothingNamesItsTable()
    {
        IReadOnlyList<SqlSyntaxTree> trees = [new PgQueryParser().Parse("CREATE TABLE public.t (a int CHECK (a > 0)); CREATE INDEX i ON public.t (a) WHERE a > 0;")];

        Assert.AreSame(trees, OwnTableQualifiers.Apply(trees));
    }

    private static string CheckTree(string sql)
        => new PgQueryParser().Parse(sql).Nodes.OfType<ConstraintNode>().Single().CheckExpressionAst!;

    /// <summary>The column references' fields, the part of the tree the qualifier is in (locations differ with the text).</summary>
    private static string Fields(string? ast)
        => string.Join(" | ", System.Text.RegularExpressions.Regex.Matches(ast!, "\"fields\":\\[[^\\]]*\\]").Select(static match => match.Value));
}

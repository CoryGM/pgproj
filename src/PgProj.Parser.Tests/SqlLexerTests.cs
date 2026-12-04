namespace PgProj.Parser.Tests;

/// <summary>G-380: the lexer the code outside the parser uses to find words in SQL text, so a word in a quoted name, a string, or a comment is not one.</summary>
[TestClass]
public sealed class SqlLexerTests
{
    [TestMethod]
    public void AQuotedNameAStringAndADollarQuotedBodyAreOneTokenEach()
    {
        const string sql = "UNIQUE (\"a DEFERRABLE\") DEFERRABLE -- DEFERRABLE\n'x DEFERRABLE' $é$ DEFERRABLE $é$";

        var tokens = SqlLexer.Tokens(sql)!.Select(token => sql[token.Start..token.End]).ToArray();

        CollectionAssert.AreEqual(new[] { "UNIQUE", "(", "\"a DEFERRABLE\"", ")", "DEFERRABLE", "-- DEFERRABLE", "'x DEFERRABLE'", "$é$ DEFERRABLE $é$" }, tokens);
        Assert.IsTrue(SqlLexer.IsComment("-- DEFERRABLE"));
        Assert.IsTrue(SqlLexer.IsKeyword("deferrable", "DEFERRABLE"));
        Assert.IsFalse(SqlLexer.IsKeyword("\"DEFERRABLE\"", "DEFERRABLE"));
    }

    [TestMethod]
    public void AnUnterminatedStringHasNoTokens()
    {
        Assert.IsNull(SqlLexer.Tokens("SELECT 'open"));
        Assert.IsNull(SqlLexer.WithoutComments("SELECT 'open"));
    }

    [TestMethod]
    [DataRow("SELECT 'a--b'; -- gone\nSELECT 1;", "SELECT 'a--b';  \nSELECT 1;")]
    [DataRow("/* a /* nested */ b */SELECT 1;", " SELECT 1;")]
    [DataRow("SELECT \"/*\" FROM t; /* gone */", "SELECT \"/*\" FROM t;  ")]
    [DataRow("DO $$ BEGIN -- gone\n NULL; RAISE NOTICE '--'; END $$;", "DO $$ BEGIN  \n NULL; RAISE NOTICE '--'; END $$;")]
    [DataRow("DO $b$ BEGIN /* gone */ PERFORM 1; END $b$;", "DO $b$ BEGIN   PERFORM 1; END $b$;")]
    public void CommentsAreTakenOutOutsideStringsAndInsideBodies(string sql, string expected)
    {
        Assert.AreEqual(expected, SqlLexer.WithoutComments(sql));
    }
}

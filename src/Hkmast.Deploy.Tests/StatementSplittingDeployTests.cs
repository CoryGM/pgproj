// G-459 (package P5)
namespace Hkmast.Deploy.Tests;

/// <summary>
/// How <see cref="SqlStatementSplitter"/> cuts a script into the statements <c>publish --execute</c> runs one at a time: what a comment, a quoted name, a string, a
/// dollar quote, a <c>BEGIN ATOMIC</c> body and a parenthesis hold is kept with its statement, each is kept as written, and a script that ends inside one of them is
/// the last statement as written, not a failure.
/// </summary>
[TestClass]
public sealed class StatementSplittingDeployTests
{
    private const string Routine = "CREATE FUNCTION f() RETURNS int LANGUAGE sql BEGIN ATOMIC ";

    [TestMethod]
    public void ANullScriptIsRefused()
        => Assert.ThrowsExactly<ArgumentNullException>(static () => SqlStatementSplitter.Split(null!));

    [TestMethod]
    public void AMinusSignIsNotALineComment()
        => AssertSplit("SELECT 5-1; SELECT 2;", "SELECT 5-1", "SELECT 2");

    [TestMethod]
    public void ALineCommentRightAfterASemicolonDoesNotTakeTheSemicolon()
        => AssertSplit("SELECT 1;-- the next one\nSELECT 2;", "SELECT 1", "-- the next one\nSELECT 2");

    [TestMethod]
    public void CommentsAreKeptInTheirStatementAsWritten()
    {
        AssertSplit("SELECT 1 -- one\n, 2;", "SELECT 1 -- one\n, 2");
        AssertSplit("SELECT /* the first */ 1;", "SELECT /* the first */ 1");
        AssertSplit("SELECT 1 -- the last", "SELECT 1 -- the last");
    }

    [TestMethod]
    [DataRow("SELECT 1 -", DisplayName = "a minus sign")]
    [DataRow("SELECT 1 /", DisplayName = "a slash")]
    [DataRow("SELECT x", DisplayName = "a word")]
    [DataRow("SELECT 1 AS \"a\"", DisplayName = "a quoted name")]
    [DataRow("SELECT 'a'", DisplayName = "a string")]
    [DataRow("SELECT 1 $", DisplayName = "a dollar sign")]
    public void AScriptEndingInOneCharacterOfAKindIsItsLastStatement(string script)
        => AssertSplit("SELECT 0; " + script, "SELECT 0", script);

    [TestMethod]
    [DataRow("SELECT \"a;b", DisplayName = "a quoted name")]
    [DataRow("SELECT 'a;b", DisplayName = "a string")]
    [DataRow("SELECT E'a;\\", DisplayName = "an escape string ending in a backslash")]
    [DataRow("SELECT $$a;b", DisplayName = "a dollar quote")]
    [DataRow("SELECT $abc", DisplayName = "a dollar quote tag")]
    [DataRow("/* a; b", DisplayName = "a block comment")]
    [DataRow("/* a; /", DisplayName = "a block comment ending in a slash")]
    [DataRow("/* a; *", DisplayName = "a block comment ending in an asterisk")]
    public void AScriptEndingInsideSomethingUnclosedEndsThere(string script)
        => AssertSplit("SELECT 0; " + script, "SELECT 0", script);

    [TestMethod]
    public void AScriptMayStartWithAString()
        => AssertSplit("'a;b'; SELECT 2;", "'a;b'", "SELECT 2");

    [TestMethod]
    public void AnEscapeStringKeepsItsBackslashEscapeAfterADoubledQuote()
        => AssertSplit("SELECT E'a''b\\';c'; SELECT 2;", "SELECT E'a''b\\';c'", "SELECT 2");

    [TestMethod]
    public void AnEscapeStringIsKnownByTheCharacterBeforeItsE()
    {
        // The E starts the token, so a backslash escapes the quote after it; in xe'...' the E ends a name and the string is a plain one.
        AssertSplit("SELECT E'ab\\';x'; SELECT 2;", "SELECT E'ab\\';x'", "SELECT 2");
        AssertSplit("SELECT xe'ab\\'; SELECT 2;", "SELECT xe'ab\\'", "SELECT 2");
        AssertSplit("SELECT E'a_\\';x'; SELECT 2;", "SELECT E'a_\\';x'", "SELECT 2");
    }

    [TestMethod]
    public void ADollarQuoteTagStartsWithALetterOrUnderscoreAndHoldsNoControlCharacter()
    {
        AssertSplit("SELECT 1 $1$; SELECT 2 $1$;", "SELECT 1 $1$", "SELECT 2 $1$");
        AssertSplit("SELECT 1 $\u007F$; SELECT 2 $\u007F$;", "SELECT 1 $\u007F$", "SELECT 2 $\u007F$");
    }

    [TestMethod]
    public void TheWordAtomicOutsideARoutineOpensNoBody()
    {
        AssertSplit("SELECT atomic FROM t; SELECT 2;", "SELECT atomic FROM t", "SELECT 2");
        AssertSplit("SELECT begin atomic FROM t; SELECT 2;", "SELECT begin atomic FROM t", "SELECT 2");
        AssertSplit("ALTER FUNCTION f() SET search_path = begin, atomic; SELECT 2;", "ALTER FUNCTION f() SET search_path = begin, atomic", "SELECT 2");
        AssertSplit("BEGIN; atomic; SELECT 2;", "BEGIN", "atomic", "SELECT 2");
        AssertSplit("CREATE OR begin atomic; SELECT 2;", "CREATE OR begin atomic", "SELECT 2");
    }

    [TestMethod]
    [DataRow("CREATE FUNCTION begin() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$", DisplayName = "a routine named begin")]
    [DataRow("CREATE FUNCTION f(atomic int) RETURNS int LANGUAGE sql AS $$ SELECT 1 $$", DisplayName = "an argument named atomic")]
    public void OnlyBeginThenAtomicOpensABody(string routine)
        => AssertSplit(routine + "; SELECT 2;", routine, "SELECT 2");

    [TestMethod]
    public void CaseOutsideABodyIsNotCounted()
        => AssertSplit("SELECT CASE WHEN true THEN \"a\"END FROM t; SELECT 2;", "SELECT CASE WHEN true THEN \"a\"END FROM t", "SELECT 2");

    [TestMethod]
    public void AnEndOutsideABodyDoesNotCloseTheNextRoutinesBody()
        => AssertSplit(
            "BEGIN; SELECT 1; END; " + Routine + "SELECT 1; SELECT 2; END; SELECT 3;",
            "BEGIN", "SELECT 1", "END", Routine + "SELECT 1; SELECT 2; END", "SELECT 3");

    [TestMethod]
    [DataRow("a_end", DisplayName = "a name holding _end")]
    [DataRow("\"a\"_end", DisplayName = "a quoted name then a name starting _end")]
    public void AWordInsideANameDoesNotEndABody(string column)
        => AssertSplit(
            Routine + $"SELECT {column} FROM t; SELECT 2; END; SELECT 3;",
            Routine + $"SELECT {column} FROM t; SELECT 2; END", "SELECT 3");

    [TestMethod]
    public void AStrayClosingParenthesisDoesNotChangeHowLaterParenthesesHoldSemicolons()
        => AssertSplit(
            "SELECT 1); CREATE RULE r AS ON INSERT TO t DO ALSO (INSERT INTO a VALUES (1); INSERT INTO b VALUES (2));",
            "SELECT 1)", "CREATE RULE r AS ON INSERT TO t DO ALSO (INSERT INTO a VALUES (1); INSERT INTO b VALUES (2))");

    private static void AssertSplit(string script, params string[] expected)
    {
        var statements = SqlStatementSplitter.Split(script);
        CollectionAssert.AreEqual(expected, statements.ToArray(), string.Join("\n---\n", statements));
    }
}

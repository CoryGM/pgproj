namespace PgProj.Parser.Tests;

/// <summary>G-379: a deploy script's last statement is given its <c>;</c> when it has none, so it cannot run into the SQL pgproj puts after it.</summary>
[TestClass]
public sealed class ScriptStatementEndTests
{
    [TestMethod]
    [DataRow("UPDATE t SET x = 1", "UPDATE t SET x = 1;")]
    [DataRow("UPDATE t SET x = 1\n", "UPDATE t SET x = 1;\n")]
    [DataRow("UPDATE t SET x = 1 -- last\n", "UPDATE t SET x = 1; -- last\n")]
    [DataRow("UPDATE t SET x = 1 /* a /* nested */ comment */", "UPDATE t SET x = 1; /* a /* nested */ comment */")]
    [DataRow("SELECT 'it''s; here'", "SELECT 'it''s; here';")]
    [DataRow("DO $é$ BEGIN PERFORM 1; END $é$", "DO $é$ BEGIN PERFORM 1; END $é$;")]
    [DataRow("SELECT 'é' AS \"naïve\"", "SELECT 'é' AS \"naïve\";")]
    [DataRow("INSERT INTO t VALUES (:'value')", "INSERT INTO t VALUES (:'value');")]
    public void ALastStatementWithoutASemicolonGetsOne(string script, string expected)
    {
        Assert.AreEqual(expected, ScriptStatementEnd.Terminate(script));
    }

    [TestMethod]
    [DataRow("UPDATE t SET x = 1;")]
    [DataRow("UPDATE t SET x = 1; -- done\n")]
    [DataRow("UPDATE t SET x = 1;\n/* done */\n")]
    [DataRow("-- nothing\n/* at all */")]
    [DataRow("")]
    [DataRow("SELECT 'unterminated")]
    public void AScriptThatAlreadyEndsHasNothingToRunOrCannotBeReadIsUnchanged(string script)
    {
        Assert.AreEqual(script, ScriptStatementEnd.Terminate(script));
    }
}

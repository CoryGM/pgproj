using PgProj.Diff;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-379: <c>publish --execute</c> runs the script one statement at a time, so every statement boundary has to be where PostgreSQL puts it: a block comment
/// nests, a dollar-quote tag may hold any identifier character (non-ASCII ones too), and a pre- or post-deploy script whose last statement has no <c>;</c>
/// ends at the end of the script, as <c>build</c> checked it and as psql runs a file, instead of running into the next statement.
/// </summary>
[TestClass]
public sealed class DeployScriptStatementBoundaryTests
{
    [TestMethod]
    public void ABlockCommentHoldingAnotherBlockCommentIsOneComment()
    {
        var statements = SqlStatementSplitter.Split("/*\nDELETE FROM audit; /* old cleanup */\nDELETE FROM log;\n-- */\nSELECT 1;");

        Assert.HasCount(1, statements, string.Join("\n---\n", statements));
        Assert.IsTrue(statements[0].EndsWith("SELECT 1", StringComparison.Ordinal), statements[0]);
    }

    [TestMethod]
    public void BlockCommentsNestSeveralLevelsDeep()
    {
        var statements = SqlStatementSplitter.Split("SELECT 1 /* a /* b /* c; */ d; */ e; */;\nSELECT 2;");

        Assert.HasCount(2, statements, string.Join("\n---\n", statements));
        Assert.AreEqual("SELECT 2", statements[1]);
    }

    [TestMethod]
    public void TheLeadingCommentsOfAStatementNestToo()
    {
        Assert.AreEqual("COMMENT ON TABLE a IS 'x'", CommentStatementOperation.WithoutLeadingComments("/* outer /* inner */ still outer */\nCOMMENT ON TABLE a IS 'x'"));
    }

    [TestMethod]
    [DataRow("$é$")]
    [DataRow("$café_1$")]
    [DataRow("$€$")]
    [DataRow("$_9$")]
    public void ADollarQuoteTagMayHoldAnyIdentifierCharacter(string tag)
    {
        var statements = SqlStatementSplitter.Split($"DO {tag} BEGIN PERFORM 1; PERFORM 2; END {tag};\nSELECT 1;");

        Assert.HasCount(2, statements, string.Join("\n---\n", statements));
        Assert.AreEqual($"DO {tag} BEGIN PERFORM 1; PERFORM 2; END {tag}", statements[0]);
    }

    [TestMethod]
    public void ADollarSignFollowedByADigitIsNotATag()
    {
        // $1 is a parameter: a tag cannot start with a digit, so the ; after it ends the statement.
        var statements = SqlStatementSplitter.Split("PREPARE p(int) AS SELECT $1; SELECT '$1$';");

        Assert.HasCount(2, statements, string.Join("\n---\n", statements));
    }

    [TestMethod]
    public void APreDeployScriptWithoutAFinalSemicolonEndsAtTheEndOfTheScript()
    {
        var script = new ScriptWriter().Write(Batch(pre: "UPDATE t SET x = 1", post: null));

        var statements = SqlStatementSplitter.Split(script);

        CollectionAssert.AreEqual(new[] { "UPDATE t SET x = 1", "COMMENT ON TABLE t IS 'x'" }, statements.ToArray(), script);
    }

    [TestMethod]
    public void APostDeployScriptWithoutAFinalSemicolonEndsAtTheEndOfTheScript()
    {
        var batch = Batch(pre: null, post: "UPDATE t SET x = 1") with { PostDeploymentScripts = ["UPDATE t SET x = 1", "UPDATE t SET y = 2"] };

        var statements = SqlStatementSplitter.Split(new ScriptWriter().Write(batch));

        CollectionAssert.AreEqual(new[] { "COMMENT ON TABLE t IS 'x'", "UPDATE t SET x = 1", "UPDATE t SET y = 2" }, statements.ToArray());
    }

    [TestMethod]
    public void AScriptEndingInALineCommentAfterItsLastStatementStillEndsThere()
    {
        var script = new ScriptWriter().Write(Batch(pre: "UPDATE t SET x = 1 -- the last one", post: null));

        var statements = SqlStatementSplitter.Split(script);

        Assert.HasCount(2, statements, script);
        Assert.AreEqual("UPDATE t SET x = 1", statements[0]);
        StringAssert.EndsWith(statements[1], "COMMENT ON TABLE t IS 'x'");
        StringAssert.Contains(script, "-- the last one", "The user's comment is kept.");
    }

    [TestMethod]
    public void AScriptEndingInABlockCommentAfterItsLastStatementStillEndsThere()
    {
        var script = new ScriptWriter().Write(Batch(pre: "UPDATE t SET x = 1\n/* done */\n", post: null));

        var statements = SqlStatementSplitter.Split(script);

        Assert.HasCount(2, statements, script);
        Assert.AreEqual("UPDATE t SET x = 1", statements[0]);
    }

    [TestMethod]
    public void AScriptEndingInASemicolonThenACommentIsLeftAsWritten()
    {
        const string pre = "UPDATE t SET x = 1; -- done";
        var script = new ScriptWriter().Write(Batch(pre: pre, post: null));

        var statements = SqlStatementSplitter.Split(script);

        StringAssert.StartsWith(script, pre + Environment.NewLine);
        Assert.HasCount(2, statements, script);
        Assert.AreEqual("UPDATE t SET x = 1", statements[0]);
    }

    [TestMethod]
    public void AScriptOfOnlyCommentsGetsNoSemicolon()
    {
        const string pre = "-- nothing to do\n/* yet */";
        var script = new ScriptWriter().Write(Batch(pre: pre, post: null));

        StringAssert.StartsWith(script, pre + Environment.NewLine);
        Assert.HasCount(1, SqlStatementSplitter.Split(script), script);
    }

    [TestMethod]
    public void ATenantScriptAfterItsSetupLinesEndsAtTheEndOfTheScript()
    {
        // The shape DeployScripts.ForTenant gives a tenant's pre-deploy script: its setup lines, then the tenant's own script.
        var pre = "SET LOCAL pgproj.tenant_schema = 'acme';\nSET LOCAL pgproj.tenant_id = 'acme';\nINSERT INTO acme.log VALUES (1)";

        var statements = SqlStatementSplitter.Split(new ScriptWriter().Write(Batch(pre: pre, post: null)));

        Assert.HasCount(4, statements, string.Join("\n---\n", statements));
        Assert.AreEqual("INSERT INTO acme.log VALUES (1)", statements[2]);
    }

    [TestMethod]
    public void AScriptEndingInADollarQuotedBodyWithoutASemicolonEndsThere()
    {
        var statements = SqlStatementSplitter.Split(new ScriptWriter().Write(Batch(pre: "DO $é$ BEGIN PERFORM 1; END $é$", post: null)));

        CollectionAssert.AreEqual(new[] { "DO $é$ BEGIN PERFORM 1; END $é$", "COMMENT ON TABLE t IS 'x'" }, statements.ToArray());
    }

    [TestMethod]
    public void ACommentWhoseTextHoldsTheDoBlocksTagGetsAnotherTag()
    {
        var operation = new CommentStatementOperation
        {
            NodeId = "t",
            NodeKind = ChangeNodeKind.Table,
            Statement = "COMMENT ON TABLE t IS 'ends with $pgproj_comments_only$ and $pgproj_comments_only_1$'",
        };

        var sql = operation.GenerateSql();

        var statements = SqlStatementSplitter.Split(sql + "\nSELECT 1;");
        Assert.HasCount(2, statements, sql);
        StringAssert.Contains(sql, "DO $pgproj_comments_only_2$");
        StringAssert.EndsWith(sql, "$pgproj_comments_only_2$;");
        StringAssert.Contains(sql, operation.Statement + ";");
    }

    private static OperationBatch Batch(string? pre, string? post)
        => new()
        {
            Operations = [new TestOperation("COMMENT ON TABLE t IS 'x';") { NodeId = "t", NodeKind = ChangeNodeKind.Table }],
            PreDeploymentScripts = pre is null ? [] : [pre],
            PostDeploymentScripts = post is null ? [] : [post],
        };

    private sealed record TestOperation : SqlOperation
    {
        private readonly string _sql;

        public TestOperation(string sql) => _sql = sql;

        public override string GenerateSql() => _sql;
    }
}

using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-416: an index written inside <c>CREATE SCHEMA s ...</c> is built by <c>publish --concurrently</c> after the commit, and PostgreSQL binds the names it writes
/// without a schema (a function in its key or predicate) along the session's path. Like the transaction's script (G-415), each such statement runs with <c>s</c>
/// first on the path (<c>SET search_path TO s, ...</c>) and the session's path put back after it.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SchemaElementConcurrentDeployTests
{
    private const string Live = """
        CREATE SCHEMA s
            CREATE TABLE t (id int, v text);
        CREATE TABLE public.u (id int, v text);

        """;

    private const string WithElementIndex = """
        CREATE SCHEMA s
            CREATE TABLE t (id int, v text)
            CREATE INDEX t_v ON t (lower(v));
        CREATE TABLE public.u (id int, v text);

        """;

    [TestMethod]
    public void AnElementsIndexIsBuiltConcurrentlyWithTheSchemaFirstOnThePath_AndThePathIsPutBack()
    {
        var plan = Plan(Live, WithElementIndex);

        Assert.AreEqual(1, plan.AfterCommit.Count, plan.AfterCommitScript());
        Assert.AreEqual("s", plan.AfterCommit[0].SchemaElementOf);
        var script = plan.AfterCommitScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var enter = script.IndexOf("SET search_path TO s, public;", StringComparison.Ordinal);
        var build = script.IndexOf("CREATE INDEX CONCURRENTLY \"t_v\" ON \"s\".\"t\"", StringComparison.Ordinal);
        var leave = script.IndexOf("RESET search_path;", StringComparison.Ordinal);
        Assert.IsTrue(enter >= 0 && enter < build && build < leave, script);
        StringAssert.Contains(script, "lower(v)", "the index is built as written");
        StringAssert.Contains(script, "-- Written in CREATE SCHEMA s: created with that schema first on the search path, as PostgreSQL creates it.");
    }

    [TestMethod]
    public void AProjectsSearchPath_IsWhatFollowsTheSchema_AndWhatIsPutBackAfterTheIndex()
    {
        var plan = Plan(Live, WithElementIndex);

        var script = plan.AfterCommitScript(["app", "public"]);

        StringAssert.Contains(script, "SET search_path TO s, app, public;");
        StringAssert.Contains(script, "SET search_path TO app, public;");
        Assert.DoesNotContain("RESET search_path", script);
    }

    [TestMethod]
    public void TheStatementsOfOneElementsIndexShareOneSet_AndTheCommentIsInsideIt()
    {
        var plan = Plan(Live, WithElementIndex.Replace("lower(v));", "lower(v));\nCOMMENT ON INDEX s.t_v IS 'by v';", StringComparison.Ordinal));

        Assert.AreEqual(2, plan.AfterCommit.Count, plan.AfterCommitScript());
        Assert.IsTrue(plan.AfterCommit.All(static step => step.SchemaElementOf == "s"));
        var script = plan.AfterCommitScript();
        Assert.AreEqual(1, Count(script, "SET search_path TO s, public;"), script);
        Assert.AreEqual(1, Count(script, "RESET search_path;"), script);
        Assert.IsTrue(script.IndexOf("COMMENT ON INDEX", StringComparison.Ordinal) < script.IndexOf("RESET search_path;", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AnIndexWrittenOnItsOwn_IsBuiltOnTheSessionsPath()
    {
        var plan = Plan(Live, Live + "CREATE INDEX t_v ON s.t (lower(v));\nCREATE INDEX u_v ON public.u (lower(v));");

        Assert.AreEqual(2, plan.AfterCommit.Count, plan.AfterCommitScript());
        Assert.IsTrue(plan.AfterCommit.All(static step => step.SchemaElementOf is null));
        Assert.DoesNotContain("search_path", plan.AfterCommitScript(["app", "public"]));
    }

    [TestMethod]
    public void AnElementsIndexBetweenTwoOthers_GetsItsOwnSetAndRestore()
    {
        var plan = Plan(Live, Live + "CREATE INDEX u_v ON public.u (lower(v));\nCREATE SCHEMA s\n    CREATE INDEX t_v ON t (lower(v));");

        var script = plan.AfterCommitScript().Replace("\r\n", "\n", StringComparison.Ordinal);
        var other = script.IndexOf("CREATE INDEX CONCURRENTLY \"u_v\"", StringComparison.Ordinal);
        var enter = script.IndexOf("SET search_path TO s, public;", StringComparison.Ordinal);
        var element = script.IndexOf("CREATE INDEX CONCURRENTLY \"t_v\"", StringComparison.Ordinal);
        var leave = script.IndexOf("RESET search_path;", StringComparison.Ordinal);
        Assert.IsTrue(other >= 0 && element >= 0 && enter >= 0 && leave >= 0, script);
        // The index on its own is built either before the SET or after the restore, never inside the element's run.
        Assert.IsTrue(enter < element && element < leave, script);
        Assert.IsFalse(other > enter && other < leave, script);
    }

    [TestMethod]
    public void AChangedElementsIndex_IsSwappedInWithTheSchemaFirstOnThePath()
    {
        var plan = Plan(WithElementIndex, WithElementIndex.Replace("lower(v)", "upper(v)", StringComparison.Ordinal));

        Assert.AreEqual(3, plan.AfterCommit.Count, plan.AfterCommitScript());
        Assert.IsTrue(plan.AfterCommit.All(static step => step.SchemaElementOf == "s"));
        var script = plan.AfterCommitScript();
        Assert.AreEqual(1, Count(script, "SET search_path TO s, public;"), script);
        Assert.AreEqual(1, Count(script, "RESET search_path;"), script);
    }

    [TestMethod]
    public void TheEnterAndLeaveStatementsAreTheOnesTheTransactionsScriptUses()
    {
        Assert.AreEqual("SET search_path TO s, public;", SchemaElementSession.EnterStatement("s", null));
        Assert.AreEqual("SET search_path TO s, app, public;", SchemaElementSession.EnterStatement("s", ["app", "public"]));
        Assert.AreEqual("SET search_path TO \"Odd Name\", public;", SchemaElementSession.EnterStatement("Odd Name", null));
        Assert.AreEqual("RESET search_path;", SchemaElementSession.LeaveStatement(null));
        Assert.AreEqual("SET search_path TO app, public;", SchemaElementSession.LeaveStatement(["app", "public"]));
    }

    private static int Count(string text, string find)
    {
        var count = 0;
        for (var at = text.IndexOf(find, StringComparison.Ordinal); at >= 0; at = text.IndexOf(find, at + find.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    private static ConcurrentPublishPlan Plan(string liveSql, string projectSql)
    {
        var live = Build(liveSql);
        var project = Build(projectSql);
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));
        return ConcurrentPublishPlan.Create(batch, live, 18, new HashSet<(string, string)>());
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

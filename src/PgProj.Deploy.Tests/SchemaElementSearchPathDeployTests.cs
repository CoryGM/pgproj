using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-415: PostgreSQL creates each element of <c>CREATE SCHEMA s ...</c> with <c>s</c> first on the search path, and <c>build</c> now resolves an element's
/// names so. The script deploys the element as written, with <c>s</c> put first on the path before its statements and the session's path put back after,
/// so a name in both <c>s</c> and <c>public</c> is bound to <c>s</c>'s, and one only <c>s</c> has is found.
/// </summary>
[TestClass]
public sealed class SchemaElementSearchPathDeployTests
{
    private const string Sql = """
        CREATE TABLE public.a (id int PRIMARY KEY);
        CREATE SCHEMA s
            CREATE SEQUENCE q
            CREATE TABLE a (id int PRIMARY KEY, n bigint DEFAULT nextval('q'))
            CREATE VIEW v AS SELECT id FROM a;
        CREATE TABLE public.b (id int);
        """;

    [TestMethod]
    public void TheElementsStatementsRunWithTheSchemaFirst_AndTheSessionsPathIsPutBackAfter()
    {
        var script = Script(DatabaseModel.Empty, Build(Sql), sessionSearchPath: null);

        var enter = script.IndexOf("SET search_path TO s, public;", StringComparison.Ordinal);
        var table = script.IndexOf("CREATE TABLE \"s\".\"a\"", StringComparison.Ordinal);
        var view = script.IndexOf("VIEW \"s\".\"v\" AS\nSELECT id FROM a;", StringComparison.Ordinal);
        var leave = script.LastIndexOf("RESET search_path;", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, enter, script);
        Assert.IsTrue(enter < table && table < leave && enter < view && view < leave, script);
        StringAssert.Contains(script, "DEFAULT nextval('q')", "the element is deployed as written");
        StringAssert.Contains(script, "-- Written in CREATE SCHEMA s: created with that schema first on the search path, as PostgreSQL creates it.");
    }

    [TestMethod]
    public void AnObjectWrittenOnItsOwn_RunsOnTheSessionsPath()
    {
        var script = Script(DatabaseModel.Empty, Build(Sql), sessionSearchPath: null);

        var publicTables = new[] { "CREATE TABLE \"public\".\"a\"", "CREATE TABLE \"public\".\"b\"" }.Select(text => script.IndexOf(text, StringComparison.Ordinal)).ToArray();
        Assert.IsTrue(publicTables.All(static index => index >= 0), script);
        foreach (var index in publicTables)
        {
            var lastEnter = script.LastIndexOf("SET search_path TO s, public;", index, StringComparison.Ordinal);
            var lastLeave = script.LastIndexOf("RESET search_path;", index, StringComparison.Ordinal);
            Assert.IsTrue(lastEnter < 0 || lastLeave > lastEnter, script);
        }
    }

    [TestMethod]
    public void AProjectsSearchPath_IsWhatFollowsTheSchema_AndWhatIsPutBack()
    {
        var script = Script(DatabaseModel.Empty, Build(Sql), sessionSearchPath: ["app", "public"]);

        StringAssert.Contains(script, "SET search_path TO s, app, public;");
        StringAssert.Contains(script, "SET search_path TO app, public;");
        Assert.DoesNotContain("RESET search_path", script);
    }

    [TestMethod]
    public void AScriptWithoutElements_IsUnchanged()
    {
        var script = Script(DatabaseModel.Empty, Build("CREATE SCHEMA s; CREATE TABLE s.a (id int); CREATE VIEW s.v AS SELECT id FROM s.a;"), sessionSearchPath: null);

        Assert.DoesNotContain("search_path", script);
    }

    [TestMethod]
    public void AChangedElement_IsAlteredWithTheSchemaFirst_AndADroppedOneIsNot()
    {
        var live = Build(Sql);
        var changed = Build(EndToEndEdit(Sql, "DEFAULT nextval('q'))", "DEFAULT nextval('q') + 1)").Replace("CREATE VIEW v AS SELECT id FROM a;", ";", StringComparison.Ordinal));

        var script = Script(live, changed, sessionSearchPath: null);

        var drop = script.IndexOf("DROP VIEW", StringComparison.Ordinal);
        var alter = script.IndexOf("ALTER TABLE \"s\".\"a\"", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, drop, script);
        Assert.IsGreaterThanOrEqualTo(0, alter, script);
        var enterBeforeAlter = script.LastIndexOf("SET search_path TO s, public;", alter, StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, enterBeforeAlter, script);
        var enterBeforeDrop = script.LastIndexOf("SET search_path TO s, public;", drop, StringComparison.Ordinal);
        Assert.IsTrue(enterBeforeDrop < 0 || script.LastIndexOf("RESET search_path;", drop, StringComparison.Ordinal) > enterBeforeDrop, script);
    }

    private static string EndToEndEdit(string sql, string find, string replacement)
    {
        var text = sql.Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Contains(find, text);
        return text.Replace(find, replacement, StringComparison.Ordinal);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static string Script(DatabaseModel live, DatabaseModel project, IReadOnlyList<string>? sessionSearchPath)
    {
        var generator = new ScriptGenerator();
        var batch = generator.Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));
        return generator.GenerateSqlScript(batch with { SessionSearchPath = sessionSearchPath }).Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}

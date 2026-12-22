// G-459 (package P3)
using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Semantics;
using static PgProj.Deploy.Tests.GeneratorScenario;

namespace PgProj.Deploy.Tests;

/// <summary>
/// The script's text as <c>publish</c> writes it (<see cref="ScriptWriter"/>): one blank line between statements and none before the first, and the elements of a
/// <c>CREATE SCHEMA s ...</c> run between a <c>SET search_path</c> that puts <c>s</c> first and the statement that puts the session's path back (G-415), each run
/// closed before what follows it, whether that is an object written on its own or another schema's elements.
/// </summary>
[TestClass]
public sealed class ScriptTextDeployTests
{
    [TestMethod]
    public void ARunOfElementsIsClosedBeforeAnObjectWrittenOnItsOwn_AndTheLastRunAtTheEnd()
    {
        var script = Script(DatabaseModel.Empty, Build("""
            CREATE SCHEMA s CREATE TABLE a (id int) CREATE VIEW v AS SELECT id FROM a;
            CREATE VIEW public.w AS SELECT id FROM s.v;
            CREATE SCHEMA t CREATE VIEW x AS SELECT id FROM public.w;
            """));

        Assert.AreEqual("""
            CREATE SCHEMA IF NOT EXISTS "s";

            CREATE SCHEMA IF NOT EXISTS "t";

            -- Written in CREATE SCHEMA s: created with that schema first on the search path, as PostgreSQL creates it.
            SET search_path TO s, public;

            CREATE TABLE "s"."a" (
                "id" int
            );
            -- NOTE: Constraints and indexes deploy as separate ALTER TABLE/CREATE INDEX statements.

            CREATE OR REPLACE VIEW "s"."v" AS
            SELECT id FROM a;

            RESET search_path;

            CREATE OR REPLACE VIEW "public"."w" AS
            SELECT id FROM s.v;

            -- Written in CREATE SCHEMA t: created with that schema first on the search path, as PostgreSQL creates it.
            SET search_path TO t, public;

            CREATE OR REPLACE VIEW "t"."x" AS
            SELECT id FROM public.w;

            RESET search_path;
            """.Replace("\r\n", "\n", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void TwoSchemasElementsSideBySide_EachRunHasItsOwnPath()
    {
        var script = Script(DatabaseModel.Empty, Build("CREATE SCHEMA s CREATE TABLE a (id int); CREATE SCHEMA t CREATE TABLE b (id int);"));

        var lines = script.Split('\n').Where(static line => line.StartsWith("SET search_path", StringComparison.Ordinal) || line.StartsWith("RESET", StringComparison.Ordinal)
            || line.StartsWith("CREATE TABLE", StringComparison.Ordinal)).ToArray();
        CollectionAssert.AreEqual(
            new[] { "SET search_path TO s, public;", "CREATE TABLE \"s\".\"a\" (", "RESET search_path;", "SET search_path TO t, public;", "CREATE TABLE \"t\".\"b\" (", "RESET search_path;" },
            lines,
            script);
    }

    [TestMethod]
    public void AScriptStartsWithItsFirstStatement()
    {
        var script = Script(DatabaseModel.Empty, Build("CREATE TABLE public.t (id int);"));

        Assert.StartsWith("CREATE TABLE \"public\".\"t\" (", script);
    }

    [TestMethod]
    public void WritingNoBatchIsRefused()
    {
        Assert.AreEqual("batch", Assert.ThrowsExactly<ArgumentNullException>(static () => new ScriptWriter().Write(null!)).ParamName);
    }

    [TestMethod]
    public void GeneratingWithoutChangesOrAGraphIsRefused()
    {
        var graph = new DependencyAnalyzer().Analyze(DatabaseModel.Empty, DatabaseModel.Empty);
        var changes = new DiffEngine().Diff(DatabaseModel.Empty, DatabaseModel.Empty);

        Assert.AreEqual("changes", Assert.ThrowsExactly<ArgumentNullException>(() => new ScriptGenerator().Generate(null!, graph)).ParamName);
        Assert.AreEqual("graph", Assert.ThrowsExactly<ArgumentNullException>(() => new ScriptGenerator().Generate(changes, null!)).ParamName);
    }
}

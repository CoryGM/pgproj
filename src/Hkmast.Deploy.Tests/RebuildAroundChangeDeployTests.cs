// G-459 (package P3)
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-103, G-105: what PostgreSQL records as using a column a table alter changes, or a routine or operator this publish drops and creates again, is taken out of the
/// way first and put back after, from the project, with a comment that says why: a default or a domain CHECK is detached and attached again (by its quoted name), a
/// view, policy, CHECK, or routine is dropped and created again, and so is what uses one of those, transitively. The order follows what the database recorded, also
/// where the project's text does not show it.
/// </summary>
[TestClass]
public sealed class RebuildAroundChangeDeployTests
{
    private const string Routine = "CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT x $$;";

    private const string ChangedRoutine = "CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS bigint LANGUAGE sql IMMUTABLE AS $$ SELECT x::bigint $$;";

    private const string RoutineReason = "it uses s.f(int4), which this publish drops and creates again (a change CREATE OR REPLACE can't make), and PostgreSQL won't drop it while the";

    [TestMethod]
    public void ADefaultIsTakenOffAndPutBackByItsQuotedName_SayingWhy()
    {
        const string Table = "CREATE TABLE s.t (\"co\"\"de\" int DEFAULT s.f(1));";
        var key = DatabaseModel.CreateColumnKey("s", "t", "co\"de");

        var batch = Batch(Live(Routine + Table, new LiveDependency("default", key, "s.f(int4)", null, "routine")), Build(ChangedRoutine + Table));
        var statements = Statements(batch);

        var detach = statements.IndexOf("ALTER TABLE \"s\".\"t\" ALTER COLUMN \"co\"\"de\" DROP DEFAULT;");
        var drop = IndexOf(statements, "DROP FUNCTION \"s\".\"f\"");
        var create = IndexOf(statements, "CREATE OR REPLACE FUNCTION \"s\".\"f\"");
        var attach = statements.IndexOf("ALTER TABLE \"s\".\"t\" ALTER COLUMN \"co\"\"de\" SET DEFAULT s.f(1);");
        Assert.IsTrue(detach >= 0 && detach < drop && drop < create && create < attach, Show(statements));
        Assert.AreEqual($"the default of {key} is taken off here and put back below: {RoutineReason} default exists.", batch.Operations[detach].Reason);
        Assert.AreEqual($"the default of {key} is put back.", batch.Operations[attach].Reason);
    }

    [TestMethod]
    public void ADefaultWhoseColumnTheProjectDropsIsOnlyTakenOff()
    {
        var statements = Statements(Live(Routine + "CREATE TABLE s.t (id int, code int DEFAULT s.f(1));", new LiveDependency("default", "s.t.code", "s.f(int4)", null, "routine")),
            Build(ChangedRoutine + "CREATE TABLE s.t (id int);"));

        Assert.IsGreaterThanOrEqualTo(0, statements.IndexOf("ALTER TABLE \"s\".\"t\" ALTER COLUMN \"code\" DROP DEFAULT;"), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.Contains("SET DEFAULT", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void ADomainCheckIsTakenOffAndPutBackNotValidThenValidated_SayingWhy()
    {
        const string Domain = "CREATE DOMAIN s.pos AS int CONSTRAINT pos_check CHECK (s.f(VALUE) >= 0);";

        var batch = Batch(Live(Routine + Domain, new LiveDependency("domain check", "s.pos.pos_check", "s.f(int4)", null, "routine")), Build(ChangedRoutine + Domain));
        var statements = Statements(batch);

        var detach = statements.IndexOf("ALTER DOMAIN \"s\".\"pos\" DROP CONSTRAINT \"pos_check\";");
        var attach = statements.IndexOf("ALTER DOMAIN \"s\".\"pos\" ADD CONSTRAINT \"pos_check\" CHECK (s.f(VALUE) >= 0) NOT VALID;");
        Assert.AreEqual(attach + 1, statements.IndexOf("ALTER DOMAIN \"s\".\"pos\" VALIDATE CONSTRAINT \"pos_check\";"), Show(statements));
        Assert.AreEqual($"the CHECK s.pos.pos_check is taken off here and put back below: {RoutineReason} domain check exists.", batch.Operations[detach].Reason);
        Assert.AreEqual("the CHECK s.pos.pos_check is put back, then validated.", batch.Operations[attach].Reason);
    }

    [TestMethod]
    public void ADomainCheckTheProjectRemovesIsOnlyTakenOff()
    {
        var statements = Statements(Live(Routine + "CREATE DOMAIN s.pos AS int CONSTRAINT pos_check CHECK (s.f(VALUE) >= 0);", new LiveDependency("domain check", "s.pos.pos_check", "s.f(int4)", null, "routine")),
            Build(ChangedRoutine + "CREATE DOMAIN s.pos AS int;"));

        Assert.IsFalse(statements.Any(static statement => statement.Contains("ADD CONSTRAINT", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void ACheckTheProjectStatesNotValidIsPutBackNotValidAndLeftSo()
    {
        const string Table = "CREATE TABLE s.c (n int); ALTER TABLE s.c ADD CONSTRAINT c_chk CHECK (s.f(n) >= 0) NOT VALID;";

        var statements = Statements(Live(Routine + Table, new LiveDependency("check", "s.c.c_chk", "s.f(int4)", null, "routine")), Build(ChangedRoutine + Table));

        Assert.AreEqual("ALTER TABLE \"s\".\"c\"\nADD CONSTRAINT \"c_chk\"\nCHECK (s.f(n) >= 0) NOT VALID;", statements[^1], Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.Contains("VALIDATE", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AViewTheDatabaseSaysUsesTheRoutineIsDroppedBeforeItAndCreatedAfterIt_ThoughItsTextDoesNotShowIt()
    {
        // pg_depend records the use (a regproc constant, say) where the view's text names no function: the view comes first in the project's order.
        const string View = "CREATE VIEW s.a AS SELECT 1 AS x;";

        var statements = Statements(Live(View + Routine, new LiveDependency("view", "s.a", "s.f(int4)", null, "routine")), Build(View + ChangedRoutine));

        var dropView = statements.IndexOf("DROP VIEW \"s\".\"a\";");
        var dropRoutine = IndexOf(statements, "DROP FUNCTION \"s\".\"f\"");
        var createRoutine = IndexOf(statements, "CREATE OR REPLACE FUNCTION \"s\".\"f\"");
        var createView = IndexOf(statements, "CREATE OR REPLACE VIEW \"s\".\"a\"");
        Assert.IsTrue(dropView >= 0 && dropView < dropRoutine && dropRoutine < createRoutine && createRoutine < createView, Show(statements));
    }

    [TestMethod]
    public void AViewTheDatabaseSaysUsesTheOperatorIsDroppedBeforeItAndCreatedAfterIt_SayingWhy()
    {
        const string Head = "CREATE SCHEMA s; CREATE VIEW s.a AS SELECT 1 AS x; CREATE FUNCTION s.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT a = b $$; ";
        var key = OperatorNames.CreateKey("s", "===", "integer", "integer");

        var batch = Batch(Live(Head + "CREATE OPERATOR s.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = s.same);", new LiveDependency("view", "s.a", key, null, "operator")),
            Build(Head + "CREATE OPERATOR s.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = s.same, HASHES);"));
        var statements = Statements(batch);

        var dropView = statements.IndexOf("DROP VIEW \"s\".\"a\";");
        var dropOperator = IndexOf(statements, "DROP OPERATOR");
        var createOperator = IndexOf(statements, "CREATE OPERATOR");
        var createView = IndexOf(statements, "CREATE OR REPLACE VIEW \"s\".\"a\"");
        Assert.IsTrue(dropView >= 0 && dropView < dropOperator && dropOperator < createOperator && createOperator < createView, Show(statements));
        Assert.AreEqual(
            $"s.a is dropped here and recreated below: it uses the operator {key}, which this publish drops and creates again (an operator cannot be altered), and PostgreSQL won't drop it while the view exists.",
            batch.Operations[dropView].Reason);
    }

    [TestMethod]
    public void AViewOnTheWholeTableIsRebuiltAroundAChangeToIt_SayingSo()
    {
        const string Sql = "CREATE TABLE public.t (id int, n int); CREATE VIEW public.v AS SELECT * FROM public.t;";

        var batch = Batch(Live(Sql, new LiveDependency("view", "public.v", "public.t", null)), Build(Sql.Replace("n int)", "n bigint)", StringComparison.Ordinal)));

        Assert.AreEqual(
            "public.v is dropped here and recreated below: it uses table public.t, which this publish changes, and PostgreSQL won't change it while the view exists.",
            ReasonOf(batch, "DROP VIEW \"public\".\"v\""));
    }

    [TestMethod]
    public void WhatUsesARebuiltViewOrMaterializedViewIsRebuiltToo()
    {
        const string Sql = "CREATE TABLE public.t (id int, n int); CREATE VIEW public.v AS SELECT n FROM public.t; CREATE MATERIALIZED VIEW public.mv AS SELECT n FROM public.v; "
            + "CREATE VIEW public.w AS SELECT n FROM public.mv;";

        var batch = Batch(
            Live(Sql, new LiveDependency("view", "public.v", "public.t", "n"), new LiveDependency("materialized view", "public.mv", "public.v", "n"), new LiveDependency("view", "public.w", "public.mv", "n")),
            Build(Sql.Replace("n int)", "n bigint)", StringComparison.Ordinal)));
        var statements = Statements(batch);

        CollectionAssert.AreEqual(
            new[] { "DROP VIEW \"public\".\"w\";", "DROP MATERIALIZED VIEW \"public\".\"mv\";", "DROP VIEW \"public\".\"v\";" },
            statements.Where(static statement => statement.StartsWith("DROP", StringComparison.Ordinal)).ToArray(),
            Show(statements));
        Assert.AreEqual("public.mv is dropped here and recreated below: it uses public.v, which is dropped and recreated too.", ReasonOf(batch, "DROP MATERIALIZED VIEW"));
        Assert.AreEqual("public.w is dropped here and recreated below: it uses public.mv, which is dropped and recreated too.", ReasonOf(batch, "DROP VIEW \"public\".\"w\""));
    }

    [TestMethod]
    public void WhatUsesARebuiltFunctionProcedureOrOperatorIsRebuiltToo()
    {
        const string Users = "CREATE FUNCTION s.g(x int) RETURNS int LANGUAGE sql AS $$ SELECT 1 $$; CREATE PROCEDURE s.p(x int) LANGUAGE sql AS $$ SELECT 1 $$; "
            + "CREATE FUNCTION s.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT a = b $$; CREATE OPERATOR s.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = s.same); "
            + "CREATE FUNCTION s.h1(x int) RETURNS int LANGUAGE sql AS $$ SELECT 1 $$; CREATE FUNCTION s.h2(x int) RETURNS int LANGUAGE sql AS $$ SELECT 1 $$; "
            + "CREATE FUNCTION s.h3(x int) RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;";
        var key = OperatorNames.CreateKey("s", "===", "integer", "integer");

        var batch = Batch(
            Live(Routine + Users,
                new LiveDependency("function", "s.g(int4)", "s.f(int4)", null, "routine"),
                new LiveDependency("procedure", "s.p(int4)", "s.f(int4)", null, "routine"),
                new LiveDependency("operator", key, "s.f(int4)", null, "routine"),
                new LiveDependency("function", "s.h1(int4)", "s.g(int4)", null, "routine"),
                new LiveDependency("function", "s.h2(int4)", "s.p(int4)", null, "routine"),
                new LiveDependency("function", "s.h3(int4)", key, null, "operator")),
            Build(ChangedRoutine + Users));

        Assert.AreEqual("s.h1(int4) is dropped here and recreated below: it uses s.g(int4), which is dropped and recreated too.", ReasonOf(batch, "DROP FUNCTION \"s\".\"h1\""));
        Assert.AreEqual("s.h2(int4) is dropped here and recreated below: it uses s.p(int4), which is dropped and recreated too.", ReasonOf(batch, "DROP FUNCTION \"s\".\"h2\""));
        Assert.AreEqual($"s.h3(int4) is dropped here and recreated below: it uses {key}, which is dropped and recreated too.", ReasonOf(batch, "DROP FUNCTION \"s\".\"h3\""));
    }

    [TestMethod]
    public void AViewTheProjectRemovesIsDroppedAroundAColumnChange_NotRefused()
    {
        var batch = Batch(Live("CREATE TABLE public.t (id int, n int); CREATE VIEW public.v AS SELECT n FROM public.t;", new LiveDependency("view", "public.v", "public.t", "n")),
            Build("CREATE TABLE public.t (id int, n bigint);"));
        var statements = Statements(batch);

        Assert.IsEmpty(Refusals(batch), Show(Refusals(batch)));
        CollectionAssert.AreEqual(new[] { "DROP VIEW \"public\".\"v\";", "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"n\" TYPE bigint USING \"n\"::bigint;" }, statements.ToArray(), Show(statements));
    }

    [TestMethod]
    public void ACheckNamedLikeAColumnTheAlterDropsIsStillRebuiltAroundTheColumnItUses()
    {
        var batch = Batch(Live("CREATE TABLE public.t (n int, chk int, CONSTRAINT chk CHECK (n > 0));", new LiveDependency("check", "public.t.chk", "public.t", "n")),
            Build("CREATE TABLE public.t (n bigint, CONSTRAINT chk CHECK (n > 0));"));

        Assert.AreEqual(
            "public.t.chk is dropped here and recreated below: it uses column public.t.n, which this publish changes, and PostgreSQL won't change it while the check exists.",
            ReasonOf(batch, "ALTER TABLE \"public\".\"t\" DROP CONSTRAINT \"chk\""));
    }

    [TestMethod]
    public void AViewReshapedWithNothingElseRecordedIsDroppedAndCreated_SayingWhy()
    {
        const string Table = "CREATE SCHEMA s; CREATE TABLE s.c (id int PRIMARY KEY, name text);";
        var live = Build(Table + " CREATE VIEW s.v AS SELECT c.id, c.name FROM s.c c;");
        live.Views = WithColumns(live.Views, ["id integer", "name text"]);
        var project = Build(Table + " CREATE VIEW s.v AS SELECT c.name FROM s.c c;");
        project.Views = WithColumns(project.Views, ["name text"]);

        var batch = Batch(live, project);

        Assert.AreEqual(
            "s.v is dropped here and recreated below: its output columns change in a way CREATE OR REPLACE VIEW can't make (one is removed, reordered, renamed, or retyped).",
            ReasonOf(batch, "DROP VIEW \"s\".\"v\""));
    }

    [TestMethod]
    public void AColumnRenamedUnderAViewIsOnlyRenamed()
    {
        var batch = Batch(Live("CREATE TABLE public.a (id int, code text); CREATE VIEW public.v AS SELECT code FROM public.a;", new LiveDependency("view", "public.v", "public.a", "code")),
            Build("CREATE TABLE public.a (id int,\n -- @renamed-from: code\n sku text); CREATE VIEW public.v AS SELECT sku AS code FROM public.a;"));
        var statements = Statements(batch);

        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("DROP VIEW", StringComparison.Ordinal)), Show(statements));
        Assert.IsGreaterThanOrEqualTo(0, statements.IndexOf("ALTER TABLE \"public\".\"a\" RENAME COLUMN \"code\" TO \"sku\";"), Show(statements));
    }

    private static Dictionary<string, ViewDefinition> WithColumns(IReadOnlyDictionary<string, ViewDefinition> views, IReadOnlyList<string> columns)
        => views.ToDictionary(static pair => pair.Key, pair => pair.Value with { ServerOutputColumns = columns }, StringComparer.OrdinalIgnoreCase);

    [TestMethod]
    public void AnObjectRebuiltAroundAChangeSaysWhyWhereItIsCreatedAgain()
    {
        const string Sql = "CREATE TABLE public.t (id int, n int); CREATE VIEW public.v AS SELECT n FROM public.t;";

        var batch = Batch(Live(Sql, new LiveDependency("view", "public.v", "public.t", "n")), Build(Sql.Replace("n int)", "n bigint)", StringComparison.Ordinal)));

        Assert.AreEqual(
            "public.v is recreated; it was dropped above because it uses column public.t.n, which this publish changes, and PostgreSQL won't change it while the view exists.",
            ReasonOf(batch, "CREATE OR REPLACE VIEW \"public\".\"v\""));
    }

    [TestMethod]
    public void AnEdgeTheDatabaseRecordsIsLeftOutWhereItWouldCloseACycle()
    {
        // The database says g uses f, and the project's f calls g: ordering g's drop before f's would close a cycle, so the project's order stands.
        var batch = Batch(
            Live("CREATE SCHEMA s; CREATE FUNCTION s.g(x int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN x; END $$; CREATE FUNCTION s.f(x int) RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT s.g(x); END;",
                new LiveDependency("function", "s.g(int4)", "s.f(int4)", null, "routine")),
            Build("CREATE SCHEMA s; CREATE FUNCTION s.g(x int) RETURNS int LANGUAGE plpgsql AS $$ BEGIN RETURN x + 1; END $$; CREATE FUNCTION s.f(x int) RETURNS bigint LANGUAGE sql BEGIN ATOMIC SELECT s.g(x); END;"));
        var statements = Statements(batch);

        Assert.IsLessThan(IndexOf(statements, "CREATE OR REPLACE FUNCTION \"s\".\"f\""), IndexOf(statements, "CREATE OR REPLACE FUNCTION \"s\".\"g\""), Show(statements));
        Assert.AreEqual($"s.g(int4) is dropped here and recreated below: {RoutineReason} function exists.", ReasonOf(batch, "DROP FUNCTION \"s\".\"g\""));
    }
}

// G-459 (package P3)
using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Semantics;
using static PgProj.Deploy.Tests.GeneratorScenario;

namespace PgProj.Deploy.Tests;

/// <summary>
/// The plan <see cref="ScriptGenerator"/> makes from a change set, case by case: which schemas are created, where removed objects are dropped, which changes are
/// made in place and which by a drop and a create, and how a view renamed or a view cycle left alone is handled.
/// </summary>
[TestClass]
public sealed class GeneratorPlanDeployTests
{
    [TestMethod]
    public void ASchemaWhoseOwnerAloneIsStatedIsCreatedUnderItsSchemaKey()
    {
        var batch = Batch(string.Empty, "ALTER SCHEMA s OWNER TO r;");

        var create = batch.Operations.OfType<SchemaCreateOperation>().Single();
        Assert.AreEqual("schema:s", create.NodeId);
        Assert.AreEqual("CREATE SCHEMA IF NOT EXISTS \"s\";", create.GenerateSql().Trim());
    }

    [TestMethod]
    public void ASchemaAPublicationNowNamesIsCreated()
    {
        const string Sql = "CREATE SCHEMA s1; CREATE TABLE s1.t (id int); CREATE PUBLICATION pb FOR TABLES IN SCHEMA s1";

        var statements = Statements(Sql + ";", Sql + ", s2;");

        Assert.IsGreaterThanOrEqualTo(0, statements.IndexOf("CREATE SCHEMA IF NOT EXISTS \"s2\";"), Show(statements));
    }

    [TestMethod]
    public void TwoViewsThatReadEachOtherAndAreNotChangedAreLeftAlone()
    {
        const string Cycle = "CREATE VIEW public.v2 AS SELECT NULL::bigint AS a, NULL::bigint AS b; CREATE VIEW public.v3 AS SELECT a, b FROM public.v2; "
            + "CREATE OR REPLACE VIEW public.v2 AS SELECT a, b FROM public.v3;";

        var statements = Statements(Cycle, Cycle + " CREATE TABLE public.n (id int);");

        Assert.HasCount(1, statements, Show(statements));
        Assert.StartsWith("CREATE TABLE \"public\".\"n\"", statements[0]);
    }

    [TestMethod]
    public void RemovedViewsASurvivorStoppedUsingAreDroppedAfterItsChange_DependentFirst()
    {
        var statements = Statements("CREATE TABLE public.c (id int); CREATE VIEW public.b AS SELECT id FROM public.c; CREATE VIEW public.a AS SELECT id FROM public.b; "
            + "CREATE VIEW public.v AS SELECT id FROM public.a;", "CREATE VIEW public.v AS SELECT 1 AS id;");

        CollectionAssert.AreEqual(
            new[] { "CREATE OR REPLACE VIEW \"public\".\"v\" AS\nSELECT 1 AS id;", "DROP VIEW \"public\".\"a\";", "DROP VIEW \"public\".\"b\";", "DROP TABLE \"public\".\"c\";" },
            statements.ToArray(),
            Show(statements));
    }

    [TestMethod]
    public void CompositeMovesThatCannotBeMadeAreRefusedInColumnOrder()
    {
        const string Types = "CREATE TYPE public.c1 AS (a int, b text); CREATE TYPE public.c2 AS (b text, a int); CREATE TYPE public.oa1 AS (id int, ns public.c1[]); "
            + "CREATE TYPE public.oa2 AS (id int, ns public.c2[]);";

        var refusals = Refusals(Batch(Types + "CREATE TABLE public.t (z oa1, y oa1);", Types + "CREATE TABLE public.t (z oa2, y oa2);"));

        Assert.HasCount(2, refusals);
        Assert.StartsWith("The column public.t.y moves", refusals[0]);
        Assert.StartsWith("The column public.t.z moves", refusals[1]);
    }

    [TestMethod]
    public void AMaterializedViewDroppedAndCreatedClearsNoCommentOfItsOwn()
    {
        var statements = Statements(
            "CREATE TABLE public.t (a int, b int); CREATE MATERIALIZED VIEW public.mv AS SELECT a FROM public.t; COMMENT ON MATERIALIZED VIEW public.mv IS 'x'; COMMENT ON COLUMN public.mv.a IS 'ca';",
            "CREATE TABLE public.t (a int, b int); CREATE MATERIALIZED VIEW public.mv AS SELECT a, b FROM public.t;");

        CollectionAssert.AreEqual(new[] { "DROP MATERIALIZED VIEW \"public\".\"mv\";", "CREATE MATERIALIZED VIEW \"public\".\"mv\" AS\nSELECT a, b FROM public.t;" }, statements.ToArray());
    }

    [TestMethod]
    public void RoutinesWhoseBodiesAloneChangeAreReplacedInPlace_EvenWhenOneCallsTheOther()
    {
        const string Sql = "CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT x; END; CREATE FUNCTION s.g(x int) RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT s.f(x); END;";

        var statements = Statements(Sql, Sql.Replace("SELECT x;", "SELECT x + 1;", StringComparison.Ordinal).Replace("SELECT s.f(x);", "SELECT s.f(x) + 1;", StringComparison.Ordinal));

        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("DROP", StringComparison.Ordinal)), Show(statements));
        Assert.HasCount(2, statements, Show(statements));
    }

    [TestMethod]
    public void ARoutineThatCallsOneDroppedAndCreatedAgainIsDroppedAndCreatedAroundIt()
    {
        const string Sql = "CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT x; END; CREATE FUNCTION s.g(x int) RETURNS int LANGUAGE sql BEGIN ATOMIC SELECT s.f(x); END;";

        var statements = Statements(Sql, Sql.Replace("s.f(x int) RETURNS int", "s.f(x int) RETURNS bigint", StringComparison.Ordinal).Replace("SELECT s.f(x);", "SELECT s.f(x)::int + 1;", StringComparison.Ordinal));

        CollectionAssert.AreEqual(
            new[] { "DROP FUNCTION \"s\".\"g\"(int);", "DROP FUNCTION \"s\".\"f\"(int);", "CREATE OR REPLACE FUNCTION \"s\".\"f\"", "CREATE OR REPLACE FUNCTION \"s\".\"g\"" },
            statements.Select(static statement => statement.Split('(')[0] + (statement.StartsWith("DROP", StringComparison.Ordinal) ? "(int);" : string.Empty)).ToArray(),
            Show(statements));
    }

    [TestMethod]
    public void AConfigurationWhoseParserAndMappingsChangeIsDroppedAndCreated()
    {
        var statements = Statements("CREATE TEXT SEARCH CONFIGURATION public.c (PARSER = default); ALTER TEXT SEARCH CONFIGURATION public.c ADD MAPPING FOR word WITH simple;",
            "CREATE TEXT SEARCH CONFIGURATION public.c (PARSER = public.p); ALTER TEXT SEARCH CONFIGURATION public.c ADD MAPPING FOR word WITH english_stem;");

        Assert.AreEqual("DROP TEXT SEARCH CONFIGURATION \"public\".\"c\";", statements[0], Show(statements));
    }

    [TestMethod]
    public void AServerWhoseWrapperAndOptionsChangeIsDroppedAndCreated()
    {
        CollectionAssert.AreEqual(
            new[] { "DROP SERVER \"sv\";", "CREATE SERVER \"sv\" FOREIGN DATA WRAPPER \"w2\" OPTIONS (host 'b');" },
            Statements("CREATE FOREIGN DATA WRAPPER w1; CREATE FOREIGN DATA WRAPPER w2; CREATE SERVER sv FOREIGN DATA WRAPPER w1 OPTIONS (host 'a');",
                "CREATE FOREIGN DATA WRAPPER w1; CREATE FOREIGN DATA WRAPPER w2; CREATE SERVER sv FOREIGN DATA WRAPPER w2 OPTIONS (host 'b');").ToArray());
    }

    [TestMethod]
    public void AChildsOwnGeneratedColumnIsChangedInPlaceUnderAParentThatKeepsIt()
    {
        const string Parent = "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); ";

        var statements = Statements(Parent + "CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p);",
            Parent + "CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (public.p);");

        Assert.IsTrue(statements.Any(static statement => statement.Contains("EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AColumnMadeNotNullKeepsTheNamesTheTablesBelowGiveIt()
    {
        var statements = Statements("CREATE TABLE public.q (id int, n int); CREATE TABLE public.k (n int) INHERITS (public.q);",
            "CREATE TABLE public.q (id int, n int CONSTRAINT q_x NOT NULL); CREATE TABLE public.k (n int CONSTRAINT k_x NOT NULL) INHERITS (public.q);");

        Assert.IsTrue(statements.Any(static statement => statement.Contains("EXECUTE 'ALTER TABLE \"public\".\"k\" ADD CONSTRAINT \"k_x\" NOT NULL \"n\"';", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AnElementViewDroppedToChangeItIsDroppedOutsideItsSchemasPath()
    {
        const string Sql = "CREATE SCHEMA s CREATE TABLE a (id int, n int) CREATE VIEW v AS SELECT id, n FROM a;";
        var live = WithColumns(Build(Sql), "id integer", "n integer");
        var project = WithColumns(Build(Sql.Replace("SELECT id, n", "SELECT n, id", StringComparison.Ordinal)), "n integer", "id integer");

        var script = Script(live, project);

        Assert.IsLessThan(script.IndexOf("SET search_path TO s, public;", StringComparison.Ordinal), script.IndexOf("DROP VIEW \"s\".\"v\";", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AViewColumnRenamedKeepsItsCommentAndItsTriggers()
    {
        const string Sql = "CREATE TABLE public.a (id int, code text); CREATE VIEW public.v AS SELECT id, code FROM public.a; COMMENT ON COLUMN public.v.code IS 'the code'; "
            + "CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; CREATE TRIGGER v_trg INSTEAD OF INSERT ON public.v FOR EACH ROW EXECUTE FUNCTION public.f();";

        var statements = Statements(WithColumns(Build(Sql), "id integer", "code text"),
            WithColumns(Build(Sql.Replace("SELECT id, code", "SELECT id, code AS sku", StringComparison.Ordinal).Replace("public.v.code", "public.v.sku", StringComparison.Ordinal)), "id integer", "sku text"));

        CollectionAssert.AreEqual(new[] { "ALTER VIEW \"public\".\"v\" RENAME COLUMN code TO sku;\nCREATE OR REPLACE VIEW \"public\".\"v\" AS\nSELECT id, code AS sku FROM public.a;" }, statements.ToArray());
    }

    [TestMethod]
    public void AViewColumnRenamedWithNoCommentsIsRenamedAndReplaced()
    {
        const string Sql = "CREATE TABLE public.a (id int, code text); CREATE VIEW public.v AS SELECT id, code FROM public.a;";

        var statements = Statements(WithColumns(Build(Sql), "id integer", "code text"),
            WithColumns(Build(Sql.Replace("SELECT id, code", "SELECT id, code AS sku", StringComparison.Ordinal)), "id integer", "sku text"));

        CollectionAssert.AreEqual(new[] { "ALTER VIEW \"public\".\"v\" RENAME COLUMN code TO sku;\nCREATE OR REPLACE VIEW \"public\".\"v\" AS\nSELECT id, code AS sku FROM public.a;" }, statements.ToArray());
    }

    private static DatabaseModel WithColumns(DatabaseModel model, params string[] columns)
    {
        model.Views = model.Views.ToDictionary(static pair => pair.Key, pair => pair.Value with { ServerOutputColumns = columns }, StringComparer.OrdinalIgnoreCase);
        return model;
    }

    [TestMethod]
    public void AnObjectTheGraphDoesNotHoldIsStillDropped()
    {
        // publish builds the graph from both models, so every removed object has its place in the order; a caller that builds it from the project alone still gets the drop.
        var live = Build("CREATE TABLE public.t (a int); CREATE FOREIGN DATA WRAPPER w1;");
        var project = Build("CREATE TABLE public.t (a int);");
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(project));

        CollectionAssert.AreEqual(new[] { "DROP FOREIGN DATA WRAPPER \"w1\";" }, Statements(batch).ToArray());
    }

    [TestMethod]
    public void AViewDroppedToReshapeItDoesNotClearTheDefaultsItLost()
    {
        var live = WithColumns(Build("CREATE TABLE public.t (a int, b int); CREATE VIEW public.v AS SELECT a, b FROM public.t; ALTER VIEW public.v ALTER COLUMN a SET DEFAULT 1;"), "a integer", "b integer");
        var project = WithColumns(Build("CREATE TABLE public.t (a int, b int); CREATE VIEW public.v AS SELECT b, a FROM public.t;"), "b integer", "a integer");

        CollectionAssert.AreEqual(new[] { "DROP VIEW \"public\".\"v\";", "CREATE OR REPLACE VIEW \"public\".\"v\" AS\nSELECT b, a FROM public.t;" }, Statements(live, project).ToArray());
    }
}

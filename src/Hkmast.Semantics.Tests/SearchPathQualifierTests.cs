// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): each kind of reference <see cref="SearchPathQualifier"/> resolves along the project's <c>searchPath</c> (G-93). With
/// <c>searchPath: ["shop", "public"]</c> the parser puts a name written without a schema in <c>shop</c>, the path's first schema; a statement that names an
/// existing object in <c>public</c> that way (a comment, an owner, a grant, an index's table) is found in <c>public</c>, as PostgreSQL finds it, and a type or
/// function the path finds in <c>shop</c> is written <c>shop.name</c>.
/// </summary>
[TestClass]
public sealed class SearchPathQualifierTests
{
    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser("shop").Parse("CREATE SCHEMA shop;\n" + sql)], searchPath: ["shop", "public"]);

    private static string Dump(DatabaseModel model) => string.Join(" | ", model.Diagnostics.Select(static diagnostic => $"{diagnostic.Severity}: {diagnostic.Message}"));

    [TestMethod]
    public void ANullArgumentIsRefusedByName()
    {
        Assert.AreEqual("trees", Assert.ThrowsExactly<ArgumentNullException>(() => SearchPathQualifier.Apply(null!, ["shop"])).ParamName);
        Assert.AreEqual("searchPath", Assert.ThrowsExactly<ArgumentNullException>(() => SearchPathQualifier.Apply([], null!)).ParamName);
    }

    [TestMethod]
    public void ATenantTemplatesTypeIsQualifiedAlongTheTenantsPathWhenTheProjectsPathIsPublicAlone()
    {
        var shared = new PgQueryParser().Parse("CREATE TABLE public.shared (id int);");
        var template = new PgQueryParser("tenant").Parse("CREATE TYPE mood AS ENUM ('ok'); CREATE TABLE t (id int, m mood);") with { SearchPath = ["tenant", "public"] };

        var model = new SemanticPipeline().Execute([shared, template]);

        Assert.AreEqual("tenant.mood", model.Tables["tenant.t"].Columns.Single(static column => column.Name == "m").DataType, Dump(model));
    }

    [TestMethod]
    public void ASchemaElementIsQualifiedWhenAnotherFileHasNone()
    {
        var plain = new PgQueryParser().Parse("CREATE TYPE public.mood AS ENUM ('ok'); CREATE TYPE s.mood AS ENUM ('ok');");
        var elements = new PgQueryParser().Parse("CREATE SCHEMA s CREATE TABLE a (id int PRIMARY KEY, k mood);");

        var model = new SemanticPipeline().Execute([plain, elements]);

        Assert.AreEqual("s.mood", model.Tables["s.a"].Columns.Single(static column => column.Name == "k").DataType, Dump(model));
    }

    [TestMethod]
    public void ATablesRowTypeIsATypeTheParameterIsQualifiedWith()
    {
        var model = Build("CREATE TABLE shop.r (id int); CREATE FUNCTION public.f(x r) RETURNS int LANGUAGE sql AS 'SELECT 1';");

        Assert.IsTrue(model.Functions.ContainsKey("public.f(shop.r)"), string.Join(", ", model.Functions.Keys));
    }

    [TestMethod]
    public void AnArrayParameterKeepsItsBracketsAfterItsSchema()
    {
        var model = Build("CREATE TYPE shop.mood AS ENUM ('ok'); CREATE FUNCTION public.f(m mood[]) RETURNS int LANGUAGE sql AS 'SELECT 1';");

        Assert.IsTrue(model.Functions.ContainsKey("public.f(shop.mood[])"), string.Join(", ", model.Functions.Keys));
    }

    [TestMethod]
    public void ABuiltInTypeIsPostgreSqlsEvenWhenTheFirstSchemaHasATypeOfThatName()
    {
        // pg_catalog is searched before the path, so uuid is pg_catalog.uuid, not shop.uuid.
        var model = Build("CREATE TYPE shop.uuid AS (x int); CREATE TABLE public.t (u uuid);");

        Assert.AreEqual("uuid", model.Tables["public.t"].Columns.Single().DataType);
    }

    [TestMethod]
    public void AQualifiedTypeIsLeftAsWrittenEvenWhenATypeOnThePathHasThatTextAsItsName()
    {
        var model = Build("""CREATE SCHEMA a; CREATE TYPE a.b AS (x int); CREATE TYPE shop."a.b" AS (y int); CREATE TABLE public.t (c a.b);""");

        Assert.AreEqual("a.b", model.Tables["public.t"].Columns.Single().DataType, Dump(model));
    }

    [TestMethod]
    public void ATypeFoundOnlyOffThePathIsLeftAsWrittenAndReported()
    {
        var model = Build("CREATE SCHEMA other; CREATE TYPE other.mood AS ENUM ('ok'); CREATE TABLE public.t (m mood);");

        Assert.AreEqual("mood", model.Tables["public.t"].Columns.Single().DataType);
        StringAssert.Contains(model.Diagnostics.Single(static diagnostic => diagnostic.Source == "SearchPathValidationPass").Message, "type 'mood'");
    }

    [TestMethod]
    public void ATableFoundOnlyOffThePathKeepsTheSchemaTheParserGaveIt()
    {
        var model = Build("CREATE SCHEMA other; CREATE TABLE other.t (id int); CREATE INDEX i ON t (id);");

        Assert.IsTrue(model.Indexes.ContainsKey("shop.i"), string.Join(", ", model.Indexes.Keys) + " | " + Dump(model));
    }

    [TestMethod]
    public void ACommentFindsEachKindOfObjectAlongThePath()
    {
        var model = Build("""
            CREATE TABLE public.t (id int);
            CREATE VIEW public.v AS SELECT id FROM public.t;
            CREATE MATERIALIZED VIEW public.mv AS SELECT id FROM public.t;
            CREATE INDEX i ON public.t (id);
            CREATE SEQUENCE public.q;
            CREATE FUNCTION public.g() RETURNS int LANGUAGE sql AS 'SELECT 1';
            CREATE AGGREGATE public.agg(int) (sfunc = int4pl, stype = int);
            CREATE PROCEDURE public.p(int) LANGUAGE sql AS 'SELECT 1';
            CREATE PROCEDURE public.r(text) LANGUAGE sql AS 'SELECT 1';
            CREATE TYPE public.ty AS (x int);
            CREATE DOMAIN public.dm AS int;
            COMMENT ON TABLE t IS 'table';
            COMMENT ON COLUMN t.id IS 'column';
            COMMENT ON VIEW v IS 'view';
            COMMENT ON MATERIALIZED VIEW mv IS 'materialized view';
            COMMENT ON INDEX i IS 'index';
            COMMENT ON SEQUENCE q IS 'sequence';
            COMMENT ON FUNCTION g IS 'function';
            COMMENT ON AGGREGATE agg(int) IS 'aggregate';
            COMMENT ON PROCEDURE p IS 'procedure';
            COMMENT ON ROUTINE r IS 'routine';
            COMMENT ON TYPE ty IS 'type';
            COMMENT ON DOMAIN dm IS 'domain';
            """);

        Assert.AreEqual("table", model.Tables["public.t"].Comment, Dump(model));
        Assert.AreEqual("column", model.Tables["public.t"].Columns.Single().Comment);
        Assert.AreEqual("view", model.Views["public.v"].Comment);
        Assert.AreEqual("materialized view", model.Views["public.mv"].Comment);
        Assert.AreEqual("index", model.Indexes["public.i"].Comment);
        Assert.AreEqual("sequence", model.Sequences["public.q"].Comment);
        Assert.AreEqual("function", model.Functions["public.g()"].Comment);
        Assert.AreEqual("aggregate", model.Aggregates["public.agg(int4)"].Comment);
        Assert.AreEqual("procedure", model.Procedures["public.p(int4)"].Comment);
        Assert.AreEqual("routine", model.Procedures["public.r(text)"].Comment);
        Assert.AreEqual("type", model.Types["public.ty"].Comment);
        Assert.AreEqual("domain", model.Types["public.dm"].Comment);
    }

    [TestMethod]
    public void AnUnqualifiedIndexIsInTheSchemaWhereItsTableIsFound()
    {
        var model = Build("CREATE TABLE public.t (id int); CREATE INDEX i ON t (id); COMMENT ON INDEX i IS 'index';");

        Assert.AreEqual("index", model.Indexes["public.i"].Comment, Dump(model));
    }

    [TestMethod]
    public void AnUnqualifiedIndexAttachedToAnotherIsFoundWhereItsTableIs()
    {
        var model = Build("""
            CREATE TABLE public.pt (id int) PARTITION BY RANGE (id);
            CREATE TABLE public.p1 PARTITION OF public.pt FOR VALUES FROM (1) TO (2);
            CREATE INDEX pi ON ONLY pt (id);
            CREATE INDEX p1i ON p1 (id);
            ALTER INDEX pi ATTACH PARTITION p1i;
            """);

        Assert.IsTrue(model.Indexes.ContainsKey("public.pi"), string.Join(", ", model.Indexes.Keys) + " | " + Dump(model));
        Assert.AreEqual("public.pi", model.Indexes["public.p1i"].AttachedTo, Dump(model));
    }

    [TestMethod]
    public void AnOwnerFindsEachKindOfObjectAlongThePath()
    {
        var model = Build("""
            CREATE TABLE public.t (id int);
            CREATE VIEW public.v AS SELECT id FROM public.t;
            CREATE MATERIALIZED VIEW public.mv AS SELECT id FROM public.t;
            CREATE SEQUENCE public.q;
            CREATE FUNCTION public.g() RETURNS int LANGUAGE sql AS 'SELECT 1';
            CREATE AGGREGATE public.agg(int) (sfunc = int4pl, stype = int);
            CREATE PROCEDURE public.p(int) LANGUAGE sql AS 'SELECT 1';
            CREATE TYPE public.ty AS (x int);
            CREATE DOMAIN public.dm AS int;
            ALTER TABLE t OWNER TO bob;
            ALTER VIEW v OWNER TO bob;
            ALTER MATERIALIZED VIEW mv OWNER TO bob;
            ALTER SEQUENCE q OWNER TO bob;
            ALTER FUNCTION g OWNER TO bob;
            ALTER AGGREGATE agg(int) OWNER TO bob;
            ALTER PROCEDURE p OWNER TO bob;
            ALTER TYPE ty OWNER TO bob;
            ALTER DOMAIN dm OWNER TO bob;
            """);

        var targets = model.Owners.Values.Select(static owner => owner.Target?.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var key in new[] { "public.t", "public.v", "public.mv", "public.q", "public.g()", "public.agg(int4)", "public.p(int4)", "public.ty", "public.dm" })
        {
            Assert.Contains(key, targets, string.Join(", ", targets) + " | " + Dump(model));
        }
    }

    [TestMethod]
    public void AGrantFindsEachKindOfObjectAlongThePath()
    {
        var model = Build("""
            CREATE TABLE public.t (id int);
            CREATE SEQUENCE public.q;
            CREATE SEQUENCE public.q2;
            CREATE FUNCTION public.g() RETURNS int LANGUAGE sql AS 'SELECT 1';
            CREATE PROCEDURE public.p(int) LANGUAGE sql AS 'SELECT 1';
            CREATE PROCEDURE public.r(text) LANGUAGE sql AS 'SELECT 1';
            CREATE TYPE public.ty AS (x int);
            CREATE DOMAIN public.dm AS int;
            GRANT SELECT ON TABLE t TO bob;
            GRANT SELECT ON TABLE q2 TO bob;
            GRANT USAGE ON SEQUENCE q TO bob;
            GRANT EXECUTE ON FUNCTION g TO bob;
            GRANT EXECUTE ON PROCEDURE p TO bob;
            GRANT EXECUTE ON ROUTINE r TO bob;
            GRANT USAGE ON TYPE ty TO bob;
            GRANT USAGE ON DOMAIN dm TO bob;
            """);

        var grants = string.Join(", ", model.Grants.Keys);
        foreach (var target in new[] { "public.t->", "public.q2->", "public.q->", "public.g()->", "public.p(int4)->", "public.r(text)->", "public.ty->", "public.dm->" })
        {
            Assert.IsTrue(model.Grants.Keys.Any(key => key.Contains(":" + target, StringComparison.Ordinal)), target + " in " + grants + " | " + Dump(model));
        }

        Assert.IsFalse(model.Grants.Keys.Any(static key => key.Contains("shop.", StringComparison.Ordinal)), grants);
    }

    [TestMethod]
    public void ATriggersFunctionNamedLikeABuiltInTypeIsStillQualified()
    {
        var model = Build("""
            CREATE FUNCTION shop.uuid() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TABLE public.t (id int);
            CREATE TRIGGER trg BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION uuid();
            """);

        Assert.AreEqual("shop.uuid", model.Triggers.Values.Single().FunctionName, Dump(model));
    }

    [TestMethod]
    public void AnEventTriggersFunctionIsQualified()
    {
        var model = Build("""
            CREATE FUNCTION shop.uuid() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$;
            CREATE EVENT TRIGGER et ON ddl_command_start EXECUTE FUNCTION uuid();
            """);

        Assert.AreEqual("shop.uuid", model.EventTriggers.Values.Single().FunctionName, Dump(model));
    }

    [TestMethod]
    public void AnAggregatesFunctionsAndTypesAreQualifiedAndItsOtherOptionsLeftAsWritten()
    {
        var model = Build("""
            CREATE TYPE shop.st AS (n int);
            CREATE TYPE shop.safe AS (x int);
            CREATE FUNCTION shop.uuid(shop.st, int) RETURNS shop.st LANGUAGE sql AS 'SELECT $1';
            CREATE FUNCTION shop.fin(shop.st) RETURNS int LANGUAGE sql AS 'SELECT 1';
            CREATE AGGREGATE public.agg(int) (sfunc = uuid, stype = st, finalfunc = fin, parallel = safe);
            """);

        var options = model.Aggregates.Values.Single().Options;
        Assert.AreEqual("shop.uuid", options["sfunc"], Dump(model));
        Assert.AreEqual("shop.st", options["stype"]);
        Assert.AreEqual("shop.fin", options["finalfunc"]);
        Assert.AreEqual("safe", options["parallel"]);
    }

    [TestMethod]
    public void AnAggregatesArgumentTypesAreQualifiedAVariadicOneKeepingItsMarker()
    {
        var model = Build("""
            CREATE TYPE shop.mood AS ENUM ('ok');
            CREATE AGGREGATE public.vagg(VARIADIC mood[]) (sfunc = array_cat, stype = mood[]);
            CREATE AGGREGATE public.one(mood) (sfunc = array_append, stype = mood[]);
            """);

        var arguments = model.Aggregates.Values.ToDictionary(static aggregate => aggregate.Name, static aggregate => string.Join("|", aggregate.Arguments));
        Assert.AreEqual("VARIADIC shop.mood[]", arguments["vagg"], Dump(model));
        Assert.AreEqual("shop.mood", arguments["one"]);
    }

    [TestMethod]
    public void AnOperatorsFunctionsAreQualified()
    {
        var model = Build("""
            CREATE TYPE shop.mood AS ENUM ('ok');
            CREATE FUNCTION shop.uuid(mood, mood) RETURNS boolean LANGUAGE sql AS 'SELECT true';
            CREATE FUNCTION shop.uuid(internal, oid, internal, integer) RETURNS float8 LANGUAGE internal AS 'eqsel';
            CREATE FUNCTION shop.uuid(internal, oid, internal, smallint, internal) RETURNS float8 LANGUAGE internal AS 'eqjoinsel';
            CREATE OPERATOR public.=== (LEFTARG = mood, RIGHTARG = mood, FUNCTION = uuid, RESTRICT = uuid, JOIN = uuid);
            """);

        var @operator = model.Operators.Values.Single();
        Assert.AreEqual("shop.uuid", @operator.FunctionName, Dump(model));
        Assert.AreEqual("shop.uuid", @operator.RestrictFunction);
        Assert.AreEqual("shop.uuid", @operator.JoinFunction);
    }

    [TestMethod]
    public void ACastsFunctionAndItsArgumentTypesAreQualified()
    {
        var model = Build("""
            CREATE TYPE shop.a AS (x int);
            CREATE TYPE shop.b AS (y int);
            CREATE FUNCTION shop.uuid(shop.a) RETURNS shop.b LANGUAGE sql AS 'SELECT ROW(1)::shop.b';
            CREATE CAST (a AS b) WITH FUNCTION uuid(a);
            """);

        var cast = model.Casts.Values.Single();
        Assert.AreEqual("shop.uuid", cast.FunctionName, Dump(model));
        CollectionAssert.AreEqual(new[] { "shop.a" }, cast.FunctionArguments.ToArray());
    }

    [TestMethod]
    public void ALikeSourceIsATableOrACompositeType()
    {
        var model = Build("""
            CREATE TABLE public.src (y int);
            CREATE TYPE public.ct AS (x int);
            CREATE TABLE public.from_table (LIKE src);
            CREATE TABLE public.from_type (LIKE ct);
            """);

        CollectionAssert.AreEqual(new[] { "y" }, model.Tables["public.from_table"].Columns.Select(static column => column.Name).ToArray(), Dump(model));
        CollectionAssert.AreEqual(new[] { "x" }, model.Tables["public.from_type"].Columns.Select(static column => column.Name).ToArray(), Dump(model));
    }
}

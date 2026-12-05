using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-415: an element of <c>CREATE SCHEMA s ...</c> depends on the object PostgreSQL binds it to, which is the one in <c>s</c> when <c>s</c> and <c>public</c>
/// both have the name (PostgreSQL creates the element with <c>s</c> first on the search path). Before, the graph also pointed at <c>public</c>'s, which
/// the search path found first.
/// </summary>
[TestClass]
public sealed class SchemaElementDependencyTests
{
    private const string Sql = """
        CREATE TABLE public.a (id int PRIMARY KEY);
        CREATE SEQUENCE public.q;
        CREATE TYPE public.mood AS ENUM ('ok');
        CREATE FUNCTION public.f() RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 1';
        CREATE FUNCTION public.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE SCHEMA s
            CREATE SEQUENCE q
            CREATE TABLE a (id int PRIMARY KEY)
            CREATE TABLE c (id int, a_id int REFERENCES a, n bigint DEFAULT nextval('q'), m int DEFAULT f(), k mood)
            CREATE INDEX ic ON c ((f() + id))
            CREATE VIEW v AS SELECT id, nextval('q') AS n FROM a
            CREATE TRIGGER t BEFORE INSERT ON c FOR EACH ROW EXECUTE FUNCTION trg();
        CREATE TYPE s.mood AS ENUM ('ok');
        CREATE FUNCTION s.f() RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT 2';
        CREATE FUNCTION s.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        """;

    [TestMethod]
    public void ATableDependsOnTheSchemasSequenceTypeAndFunction()
    {
        var dependencies = DependenciesOf(Sql, "s.c");

        CollectionAssert.IsSubsetOf(new[] { "s.q", "s.mood", "s.f()" }, dependencies);
        CollectionAssert.DoesNotContain(dependencies, "public.q");
        CollectionAssert.DoesNotContain(dependencies, "public.mood");
        CollectionAssert.DoesNotContain(dependencies, "public.f()");
    }

    [TestMethod]
    public void AViewDependsOnTheSchemasTableAndSequence()
    {
        var dependencies = DependenciesOf(Sql, "s.v");

        CollectionAssert.IsSubsetOf(new[] { "s.a", "s.q" }, dependencies);
        CollectionAssert.DoesNotContain(dependencies, "public.a");
        CollectionAssert.DoesNotContain(dependencies, "public.q");
    }

    [TestMethod]
    public void AForeignKeyAnIndexAndATriggerDependOnTheSchemasObjects()
    {
        var model = Build(Sql);
        var graph = new DependencyAnalyzer().Analyze(model);

        var foreignKey = model.Constraints.Values.Single(static constraint => constraint.ForeignKeyReferencedTable is not null);
        var index = model.Indexes.Values.Single(static index => index.Name == "ic");
        var trigger = model.Triggers.Values.Single();
        CollectionAssert.Contains(Ids(graph, foreignKey.Key), "s.a");
        CollectionAssert.DoesNotContain(Ids(graph, foreignKey.Key), "public.a");
        CollectionAssert.Contains(Ids(graph, index.Key), "s.f()");
        CollectionAssert.DoesNotContain(Ids(graph, index.Key), "public.f()");
        CollectionAssert.Contains(Ids(graph, trigger.Key), "s.trg()");
        CollectionAssert.DoesNotContain(Ids(graph, trigger.Key), "public.trg()");
    }

    [TestMethod]
    public void TheSameObjectWrittenOnItsOwn_DependsOnWhatTheProjectsPathFinds()
    {
        var dependencies = DependenciesOf(Sql + "CREATE VIEW s.w AS SELECT id, nextval('q') AS n FROM a;", "s.w");

        CollectionAssert.IsSubsetOf(new[] { "public.a", "public.q" }, dependencies);
        CollectionAssert.DoesNotContain(dependencies, "s.a");
    }

    private static string[] DependenciesOf(string sql, string key) => Ids(new DependencyAnalyzer().Analyze(Build(sql)), key);

    private static string[] Ids(DependencyGraph graph, string key) => graph.GetDependencies(key).Select(static node => node.NodeId).ToArray();

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-371: what PostgreSQL resolves in a clause when the object is created is a dependency of the object, so the object is created after it and dropped before it:
/// an operator, a function or aggregate, a cast's type, a collation, a text search configuration, or a table, in a policy's expressions, a trigger's <c>WHEN</c>,
/// a procedure's body, a column's default or generation expression, a partition key, a <c>CHECK</c>, an exclusion constraint's <c>WHERE</c>, a domain's
/// <c>CHECK</c> or <c>DEFAULT</c>, a statistics expression, or a rule's <c>WHERE</c>. Several of these were ordered only because of the order kinds are created in.
/// </summary>
[TestClass]
public sealed class ClauseDependencyTests
{
    private const string Head = "CREATE SCHEMA app; CREATE TABLE app.t (id int, n text); "
        + "CREATE FUNCTION app.tf() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$; "
        + "CREATE FUNCTION app.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT a = b'; "
        + "CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.same); "
        + "CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int); "
        + "CREATE FUNCTION app.f1(x int) RETURNS int LANGUAGE sql IMMUTABLE AS 'SELECT x'; "
        + "CREATE TYPE app.mood AS ENUM ('a'); "
        + "CREATE DOMAIN app.dpos AS int CHECK (VALUE > 0); "
        + "CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); "
        + "CREATE TEXT SEARCH CONFIGURATION app.cfg (COPY = pg_catalog.simple); "
        + "CREATE TABLE app.other (id int); ";

    private const string Operator = "app.===(";
    private const string Aggregate = "app.ag(";
    private const string F1 = "app.f1(";
    private const string Mood = "app.mood";
    private const string Ci = "collation:app.ci";
    private const string Cfg = "tsconfiguration:app.cfg";

    [TestMethod]
    // Operators.
    [DataRow("CREATE POLICY p ON app.t USING (id OPERATOR(app.===) 1);", "policy:app.t.p", Operator)]
    [DataRow("CREATE POLICY p ON app.t FOR INSERT WITH CHECK (id OPERATOR(app.===) 1);", "policy:app.t.p", Operator)]
    [DataRow("CREATE TRIGGER tr BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.id OPERATOR(app.===) 1) EXECUTE FUNCTION app.tf();", "trigger:app.t.tr", Operator)]
    [DataRow("CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT 1 OPERATOR(app.===) 1; END;", "app.p()", Operator)]
    [DataRow("CREATE TABLE app.g (id int, b boolean GENERATED ALWAYS AS (id OPERATOR(app.===) 1) STORED);", "app.g", Operator)]
    [DataRow("CREATE TABLE app.pk (id int) PARTITION BY LIST ((id OPERATOR(app.===) 1));", "app.pk", Operator)]
    [DataRow("ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (id OPERATOR(app.===) 1);", "app.t.t_ex", Operator)]
    // Functions and aggregates.
    [DataRow("CREATE POLICY p ON app.t USING (id > (SELECT app.ag(o.id) FROM app.other o));", "policy:app.t.p", Aggregate)]
    [DataRow("CREATE POLICY p ON app.t USING (app.f1(id) > 0);", "policy:app.t.p", F1)]
    [DataRow("CREATE TRIGGER tr BEFORE UPDATE ON app.t FOR EACH ROW WHEN (app.f1(NEW.id) > 0) EXECUTE FUNCTION app.tf();", "trigger:app.t.tr", F1)]
    [DataRow("CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT app.ag(id) FROM app.t; END;", "app.p()", Aggregate)]
    [DataRow("CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT app.f1(1); END;", "app.p()", F1)]
    [DataRow("CREATE TABLE app.g (id int, m int GENERATED ALWAYS AS (app.f1(id)) STORED);", "app.g", F1)]
    // Tables.
    [DataRow("CREATE POLICY p ON app.t USING (EXISTS (SELECT 1 FROM app.other o WHERE o.id = id));", "policy:app.t.p", "app.other")]
    [DataRow("CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT id FROM app.other; END;", "app.p()", "app.other")]
    // Types, through a cast.
    [DataRow("CREATE TABLE app.d (n text DEFAULT ('a'::app.mood)::text);", "app.d", Mood)]
    [DataRow("CREATE TABLE app.g (id int, m int GENERATED ALWAYS AS ((id::app.dpos)) STORED);", "app.g", "app.dpos")]
    [DataRow("CREATE TABLE app.pl (n text) PARTITION BY LIST ((n::app.mood));", "app.pl", Mood)]
    [DataRow("CREATE DOMAIN app.dd AS text CHECK (VALUE::app.mood = 'a');", "app.dd", Mood)]
    [DataRow("CREATE DOMAIN app.dd AS text DEFAULT ('a'::app.mood)::text;", "app.dd", Mood)]
    [DataRow("ALTER TABLE app.t ADD CONSTRAINT t_m CHECK (n::app.mood = 'a');", "app.t.t_m", Mood)]
    [DataRow("CREATE POLICY p ON app.t USING (n::app.mood = 'a');", "policy:app.t.p", Mood)]
    [DataRow("CREATE TRIGGER tr BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.n::app.mood = 'a') EXECUTE FUNCTION app.tf();", "trigger:app.t.tr", Mood)]
    [DataRow("CREATE STATISTICS app.st ON ((n::app.mood)), id FROM app.t;", "statistics:app.st", Mood)]
    [DataRow("CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT 'a'::app.mood; END;", "app.p()", Mood)]
    [DataRow("CREATE INDEX t_m_idx ON app.t ((n::app.mood));", "app.t_m_idx", Mood)]
    // Collations.
    [DataRow("ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (n COLLATE app.ci <> '');", "app.t.t_ex", Ci)]
    [DataRow("CREATE DOMAIN app.dd AS text DEFAULT ('a' COLLATE app.ci);", "app.dd", Ci)]
    [DataRow("CREATE TABLE app.pc (n text) PARTITION BY LIST ((lower(n COLLATE app.ci)));", "app.pc", Ci)]
    // Text search configurations.
    [DataRow("ALTER TABLE app.t ADD CONSTRAINT t_k CHECK (to_tsvector('app.cfg', n) IS NOT NULL);", "app.t.t_k", Cfg)]
    [DataRow("CREATE DOMAIN app.dd AS text CHECK (to_tsvector('app.cfg', VALUE) IS NOT NULL);", "app.dd", Cfg)]
    [DataRow("CREATE DOMAIN app.dd AS tsvector DEFAULT to_tsvector('app.cfg', 'a');", "app.dd", Cfg)]
    [DataRow("CREATE STATISTICS app.st ON (to_tsvector('app.cfg', n)), id FROM app.t;", "statistics:app.st", Cfg)]
    [DataRow("CREATE RULE r AS ON UPDATE TO app.t WHERE to_tsvector('app.cfg', NEW.n) IS NOT NULL DO ALSO NOTIFY t;", "rule:app.t.r", Cfg)]
    [DataRow("CREATE TABLE app.pt (n text) PARTITION BY LIST ((to_tsvector('app.cfg', n)));", "app.pt", Cfg)]
    public void AnObjectDependsOnWhatItsClauseNames(string sql, string nodeId, string dependency)
    {
        var graph = new DependencyAnalyzer().Analyze(new SemanticPipeline().Execute([new PgQueryParser().Parse(Head + sql)]));

        Assert.IsTrue(graph.Nodes.ContainsKey(nodeId), string.Join(", ", graph.Nodes.Keys));
        var dependencies = graph.GetDependencies(nodeId).Select(static node => node.NodeId).ToList();
        Assert.IsTrue(
            // A routine's or operator's key ends in its argument types: the name and its parenthesis are enough.
            dependencies.Any(id => dependency.EndsWith('(') ? id.StartsWith(dependency, StringComparison.Ordinal) : string.Equals(id, dependency, StringComparison.Ordinal)),
            $"{nodeId} should depend on {dependency}: {string.Join(", ", dependencies)}");
    }
}

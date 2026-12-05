namespace PgProj.Deploy.Tests;

/// <summary>
/// G-371: the clauses PostgreSQL resolves when an object is created order the publish: the object, declared before what its clause uses, is created after it, and
/// dropped before it when both are removed. Each case was planned the wrong way before the fix.
/// </summary>
[TestClass]
public sealed class ClauseDependencyOrderTests
{
    private const string Base = "CREATE SCHEMA app; CREATE TABLE app.t (id int, n text); CREATE FUNCTION app.tf() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$; ";

    private const string Op = " CREATE FUNCTION app.same(a int, b int) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT a = b'; CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.same);";
    private const string Ag = " CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int);";
    private const string Mood = " CREATE TYPE app.mood AS ENUM ('a');";
    private const string Ci = " CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);";
    private const string Cfg = " CREATE TEXT SEARCH CONFIGURATION app.cfg (COPY = pg_catalog.simple);";

    private const string OpCreate = "CREATE OPERATOR";
    private const string OpDrop = "DROP OPERATOR";
    private const string AgCreate = "CREATE AGGREGATE";
    private const string AgDrop = "DROP AGGREGATE";
    private const string MoodCreate = "CREATE TYPE \"app\".\"mood\"";
    private const string MoodDrop = "DROP TYPE \"app\".\"mood\"";
    private const string CiCreate = "CREATE COLLATION";
    private const string CiDrop = "DROP COLLATION";
    private const string CfgCreate = "CREATE TEXT SEARCH CONFIGURATION";
    private const string CfgDrop = "DROP TEXT SEARCH CONFIGURATION";

    private const string PolicyCreate = "CREATE POLICY";
    private const string PolicyDrop = "DROP POLICY";
    private const string TriggerCreate = "CREATE TRIGGER";
    private const string TriggerDrop = "DROP TRIGGER";
    private const string ProcedureCreate = "CREATE OR REPLACE PROCEDURE \"app\".\"p\"";
    private const string ProcedureDrop = "DROP PROCEDURE \"app\".\"p\"";
    private const string ConstraintCreate = "ALTER TABLE \"app\".\"t\"\nADD CONSTRAINT";
    private const string ConstraintDrop = "ALTER TABLE \"app\".\"t\" DROP CONSTRAINT";
    private const string DomainCreate = "CREATE DOMAIN \"app\".\"dd\"";
    private const string DomainDrop = "DROP DOMAIN \"app\".\"dd\"";

    public static IEnumerable<object[]> Cases()
    {
        // An operator in a policy, a trigger's WHEN, a procedure body, a generated column, a partition key, an exclusion constraint's WHERE.
        yield return ["CREATE POLICY p ON app.t USING (id OPERATOR(app.===) 1);" + Op, OpCreate, OpDrop, PolicyCreate, PolicyDrop];
        yield return ["CREATE TRIGGER tr BEFORE UPDATE ON app.t FOR EACH ROW WHEN (NEW.id OPERATOR(app.===) 1) EXECUTE FUNCTION app.tf();" + Op, OpCreate, OpDrop, TriggerCreate, TriggerDrop];
        yield return ["CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT 1 OPERATOR(app.===) 1; END;" + Op, OpCreate, OpDrop, ProcedureCreate, ProcedureDrop];
        yield return ["CREATE TABLE app.g (id int, b boolean GENERATED ALWAYS AS (id OPERATOR(app.===) 1) STORED);" + Op, OpCreate, OpDrop, "CREATE TABLE \"app\".\"g\"", "DROP TABLE \"app\".\"g\""];
        yield return ["CREATE TABLE app.pk (id int) PARTITION BY LIST ((id OPERATOR(app.===) 1));" + Op, OpCreate, OpDrop, "CREATE TABLE \"app\".\"pk\"", "DROP TABLE \"app\".\"pk\""];
        yield return ["ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (id OPERATOR(app.===) 1);" + Op, OpCreate, OpDrop, ConstraintCreate, ConstraintDrop];

        // An aggregate in a policy or a procedure body.
        yield return ["CREATE POLICY p ON app.t USING (id > (SELECT app.ag(s.id) FROM app.t s));" + Ag, AgCreate, AgDrop, PolicyCreate, PolicyDrop];
        yield return ["CREATE PROCEDURE app.p() LANGUAGE sql BEGIN ATOMIC SELECT app.ag(id) FROM app.t; END;" + Ag, AgCreate, AgDrop, ProcedureCreate, ProcedureDrop];

        // A cast to a project type in a column default, a generated column, a partition key, a domain's CHECK or DEFAULT.
        yield return ["CREATE TABLE app.d (n text DEFAULT ('a'::app.mood)::text);" + Mood, MoodCreate, MoodDrop, "CREATE TABLE \"app\".\"d\"", "DROP TABLE \"app\".\"d\""];
        yield return ["CREATE TABLE app.g (id int, m text GENERATED ALWAYS AS ((CASE WHEN id > 0 THEN 'a' END)::app.mood::text) STORED);" + Mood, MoodCreate, MoodDrop, "CREATE TABLE \"app\".\"g\"", "DROP TABLE \"app\".\"g\""];
        yield return ["CREATE TABLE app.pl (n text) PARTITION BY LIST ((n::app.mood));" + Mood, MoodCreate, MoodDrop, "CREATE TABLE \"app\".\"pl\"", "DROP TABLE \"app\".\"pl\""];
        yield return ["CREATE DOMAIN app.dd AS text CHECK (VALUE::app.mood = 'a');" + Mood, MoodCreate, MoodDrop, DomainCreate, DomainDrop];
        yield return ["CREATE DOMAIN app.dd AS text DEFAULT ('a'::app.mood)::text;" + Mood, MoodCreate, MoodDrop, DomainCreate, DomainDrop];

        // A collation in an exclusion constraint's WHERE or a domain's DEFAULT.
        yield return ["ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (n COLLATE app.ci <> '');" + Ci, CiCreate, CiDrop, ConstraintCreate, ConstraintDrop];
        yield return ["CREATE DOMAIN app.dd AS text DEFAULT ('a' COLLATE app.ci);" + Ci, CiCreate, CiDrop, DomainCreate, DomainDrop];

        // A text search configuration in a CHECK, a domain's CHECK or DEFAULT, a statistics expression, a rule's WHERE, a partition key.
        yield return ["ALTER TABLE app.t ADD CONSTRAINT t_k CHECK (to_tsvector('app.cfg', n) IS NOT NULL);" + Cfg, CfgCreate, CfgDrop, ConstraintCreate, ConstraintDrop];
        yield return ["CREATE DOMAIN app.dd AS text CHECK (to_tsvector('app.cfg', VALUE) IS NOT NULL);" + Cfg, CfgCreate, CfgDrop, DomainCreate, DomainDrop];
        yield return ["CREATE DOMAIN app.dd AS tsvector DEFAULT to_tsvector('app.cfg', 'a');" + Cfg, CfgCreate, CfgDrop, DomainCreate, DomainDrop];
        yield return ["CREATE STATISTICS app.st ON (to_tsvector('app.cfg', n)), id FROM app.t;" + Cfg, CfgCreate, CfgDrop, "CREATE STATISTICS", "DROP STATISTICS"];
        yield return ["CREATE RULE r AS ON UPDATE TO app.t WHERE to_tsvector('app.cfg', NEW.n) IS NOT NULL DO ALSO NOTIFY t;" + Cfg, CfgCreate, CfgDrop, "CREATE RULE", "DROP RULE"];
        yield return ["CREATE TABLE app.pt (n text) PARTITION BY LIST ((to_tsvector('app.cfg', n)));" + Cfg, CfgCreate, CfgDrop, "CREATE TABLE \"app\".\"pt\"", "DROP TABLE \"app\".\"pt\""];
    }

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void WhatAClauseUsesIsCreatedFirst(string extra, string usedCreate, string usedDrop, string userCreate, string userDrop)
        => DependencyOrderAssert.CreatedBefore(Base, extra, usedCreate, userCreate);

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void WhatAClauseUsesIsDroppedLast(string extra, string usedCreate, string usedDrop, string userCreate, string userDrop)
        => DependencyOrderAssert.DroppedBefore(Base, extra, userDrop, usedDrop);
}

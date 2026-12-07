using PgProj.Dependencies;
using PgProj.Deploy;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Engine.Tests;

/// <summary>
/// G-337, G-338, G-341: <c>publish</c> names each statement that gives <c>PUBLIC</c> a privilege on an object the database already has, which <c>--allow-destructive</c>
/// does not cover: a type's, routine's, or the <c>public</c> schema's default given back because the project does not revoke it, and a grant to <c>PUBLIC</c> the project adds on a table, sequence,
/// routine, type, or schema that exists. Not a grant on an object the script creates, one the database already had, or one to a role.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PublicGrantsTests
{
    private const string Objects = "CREATE SCHEMA app; CREATE TYPE app.mood AS ENUM ('a'); CREATE TABLE app.t (id integer); CREATE FUNCTION app.f() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$; ";

    [TestMethod]
    public void ATypesDefaultGivenBackIsNamed()
    {
        var found = Find(Objects + "REVOKE ALL ON TYPE app.mood FROM PUBLIC;", Objects);

        CollectionAssert.AreEqual(new[] { "GRANT ALL PRIVILEGES ON TYPE \"app\".\"mood\" TO PUBLIC;" }, found.ToArray());
        StringAssert.Contains(PublicGrants.Describe(PublicGrants.Find(Batch(Objects + "REVOKE ALL ON TYPE app.mood FROM PUBLIC;", Objects), Build(Objects + "REVOKE ALL ON TYPE app.mood FROM PUBLIC;"))), "PUBLIC is every role");
    }

    [TestMethod]
    [DataRow("GRANT SELECT ON app.t TO PUBLIC;", "GRANT SELECT ON TABLE \"app\".\"t\" TO PUBLIC;")]
    [DataRow("GRANT USAGE ON TYPE app.mood TO PUBLIC WITH GRANT OPTION;", "GRANT ALL PRIVILEGES ON TYPE \"app\".\"mood\" TO PUBLIC WITH GRANT OPTION;")]
    [DataRow("GRANT CREATE ON SCHEMA app TO PUBLIC;", "GRANT CREATE ON SCHEMA \"app\" TO PUBLIC;")]
    [DataRow("GRANT SELECT ON ALL TABLES IN SCHEMA app TO PUBLIC;", "GRANT SELECT ON ALL TABLES IN SCHEMA \"app\" TO PUBLIC;")]
    public void AGrantToPublicTheProjectAddsOnSomethingThatExistsIsNamed(string grant, string expected)
    {
        var found = Find(Objects, Objects + grant);
        CollectionAssert.AreEqual(new[] { expected }, found.ToArray(), string.Join(" | ", found));
    }

    [TestMethod]
    [DataRow("PROCEDURES")]
    [DataRow("ROUTINES")]
    public void AGrantToPublicOnAllProceduresOrRoutinesThatExistIsNamed(string kind)
    {
        // G-429: the schema has a procedure, so the grant is on something that exists.
        var objects = Objects + "CREATE PROCEDURE app.p() LANGUAGE sql AS $$ SELECT 1 $$; ";

        var found = Find(objects, objects + $"GRANT EXECUTE ON ALL {kind} IN SCHEMA app TO PUBLIC WITH GRANT OPTION;");

        CollectionAssert.AreEqual(new[] { $"GRANT ALL PRIVILEGES ON ALL {kind} IN SCHEMA \"app\" TO PUBLIC WITH GRANT OPTION;" }, found.ToArray(), string.Join(" | ", found));
    }

    [TestMethod]
    [DataRow("", "GRANT SELECT ON app.t TO PUBLIC;", "a new table")]
    [DataRow("GRANT SELECT ON app.t TO PUBLIC;", "GRANT SELECT ON app.t TO PUBLIC;", "a grant the database had")]
    [DataRow("", "GRANT SELECT ON app.t TO r;", "a role, not PUBLIC")]
    [DataRow("", "ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO PUBLIC;", "default privileges, on no existing object")]
    public void NothingElseIsNamed(string live, string project, string why)
    {
        var liveSql = live.Length == 0 && why == "a new table" ? "CREATE SCHEMA app; " : Objects + live;
        var projectSql = why == "a new table" ? "CREATE SCHEMA app; CREATE TABLE app.t (id integer); " + project : Objects + project;

        Assert.IsEmpty(Find(liveSql, projectSql), why);
    }

    [TestMethod]
    public void AGrantPutBackOnARecreatedObjectIsNotNamed()
    {
        var grant = Build(Objects + "GRANT SELECT ON app.t TO PUBLIC;").Grants.Values.Single();
        var batch = new OperationBatch
        {
            Operations = [new CreateOperation { NodeId = grant.Key, NodeKind = ChangeNodeKind.Grant, Node = grant, IsRestored = true }],
        };

        Assert.IsEmpty(PublicGrants.Find(batch, Build(Objects)));
    }

    [TestMethod]
    public void ARoutinesDefaultGivenBackIsNamedWithWhatItMeansAndHowToKeepItRevoked()
    {
        const string routines = "CREATE SCHEMA app; CREATE FUNCTION app.f() RETURNS integer LANGUAGE sql SECURITY DEFINER AS $$ SELECT 1 $$; CREATE PROCEDURE app.p() LANGUAGE sql AS $$ SELECT 1 $$; ";
        const string revokes = "REVOKE ALL ON FUNCTION app.f() FROM PUBLIC; REVOKE ALL ON PROCEDURE app.p() FROM PUBLIC;";
        var found = PublicGrants.Find(Batch(routines + revokes, routines), Build(routines + revokes));

        CollectionAssert.AreEquivalent(
            new[] { "GRANT ALL PRIVILEGES ON FUNCTION \"app\".\"f\"() TO PUBLIC;", "GRANT ALL PRIVILEGES ON PROCEDURE \"app\".\"p\"() TO PUBLIC;" },
            found.Select(static grant => grant.Statement).ToArray());
        Assert.IsTrue(found.All(static grant => grant.Reason == PublicGrantReason.DefaultGivenBack));

        var warning = PublicGrants.Describe(found);
        StringAssert.StartsWith(warning, "WARNING:");
        StringAssert.Contains(warning, "PUBLIC is every role, including roles created later");
        StringAssert.Contains(warning, "the database has it revoked and the project does not revoke it");
        StringAssert.Contains(warning, "function app.f() (SECURITY DEFINER: it runs with its owner's privileges, whoever calls it): every role can execute it.");
        StringAssert.Contains(warning, "procedure app.p(): every role can execute it.");
        Assert.IsFalse(warning.Contains("procedure app.p() (SECURITY DEFINER", StringComparison.Ordinal), "Only a SECURITY DEFINER routine says so.");
        StringAssert.Contains(warning, "To keep them revoked, add to the project:");
        StringAssert.Contains(warning, "REVOKE ALL PRIVILEGES ON FUNCTION \"app\".\"f\"() FROM PUBLIC;");
        StringAssert.Contains(warning, "pgproj init writes these REVOKE statements");
        StringAssert.Contains(warning, "If any of this is not what you want, do not run this publish.");
    }

    [TestMethod]
    public void AnAggregatesDefaultGivenBackIsNamedAsAFunctionAndNeverAsSecurityDefiner()
    {
        // G-400: an aggregate is a function to GRANT and REVOKE, so the warning names it, and gives the statement that keeps it revoked. An aggregate has no
        // SECURITY DEFINER of its own (PostgreSQL has no such option for CREATE AGGREGATE), so that wording never applies.
        const string aggregate = "CREATE SCHEMA app; CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int); ";
        const string revoke = "REVOKE ALL ON FUNCTION app.ag(int) FROM PUBLIC;";
        var found = PublicGrants.Find(Batch(aggregate + revoke, aggregate), Build(aggregate + revoke));

        Assert.AreEqual("GRANT ALL PRIVILEGES ON FUNCTION \"app\".\"ag\"(pg_catalog.int4) TO PUBLIC;", found.Single().Statement);
        Assert.AreEqual(PublicGrantReason.DefaultGivenBack, found.Single().Reason);
        var warning = PublicGrants.Describe(found);
        StringAssert.Contains(warning, "function app.ag(int4): every role can execute it.");
        StringAssert.Contains(warning, "REVOKE ALL PRIVILEGES ON FUNCTION \"app\".\"ag\"(pg_catalog.int4) FROM PUBLIC;");
        Assert.IsFalse(warning.Contains("SECURITY DEFINER", StringComparison.Ordinal), warning);
    }

    [TestMethod]
    public void AGrantToPublicOnAnAggregateThatExistsIsNamedAndOneOnANewAggregateIsNot()
    {
        const string aggregate = "CREATE SCHEMA app; CREATE AGGREGATE app.ag(int) (SFUNC = int4pl, STYPE = int); ";
        var found = Find(aggregate, aggregate + "GRANT EXECUTE ON FUNCTION app.ag(int) TO PUBLIC WITH GRANT OPTION;");
        Assert.AreEqual(1, found.Count, string.Join(" | ", found));

        Assert.IsEmpty(Find("CREATE SCHEMA app; ", aggregate + "GRANT EXECUTE ON FUNCTION app.ag(int) TO PUBLIC;"), "The aggregate is created by the script.");
        Assert.IsEmpty(Find(aggregate + "GRANT EXECUTE ON FUNCTION app.ag(int) TO PUBLIC WITH GRANT OPTION;", aggregate + "GRANT EXECUTE ON FUNCTION app.ag(int) TO PUBLIC WITH GRANT OPTION;"), "The database already had it.");
    }

    [TestMethod]
    public void ARulesDefaultGivenBackIsNamedForWhatIsCreatedFromNowOn()
    {
        const string rule = "ALTER DEFAULT PRIVILEGES REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;";
        var found = PublicGrants.Find(Batch(Objects + rule, Objects), Build(Objects + rule));

        Assert.AreEqual(PublicGrantReason.RuleGivenBack, found.Single().Reason);
        var warning = PublicGrants.Describe(found);
        StringAssert.Contains(warning, "every function and procedure created from now on: every role can execute it.");
        StringAssert.Contains(warning, "ALTER DEFAULT PRIVILEGES GRANT ALL PRIVILEGES ON FUNCTIONS TO PUBLIC;");
        StringAssert.Contains(warning, "ALTER DEFAULT PRIVILEGES REVOKE ALL PRIVILEGES ON FUNCTIONS FROM PUBLIC;");
    }

    [TestMethod]
    public void ThePublicSchemasUsageGivenBackIsNamedWithWhatItMeansAndHowToKeepItRevoked()
    {
        // G-341: the database has PUBLIC's USAGE on the public schema revoked (and, as on PostgreSQL 15 and later, no CREATE); the project says nothing.
        const string live = "REVOKE ALL ON SCHEMA public FROM PUBLIC;";
        var found = PublicGrants.Find(Batch(live, ""), Build(live));

        Assert.AreEqual("GRANT USAGE ON SCHEMA \"public\" TO PUBLIC;", found.Single().Statement, "CREATE is never given back.");
        Assert.AreEqual(PublicGrantReason.DefaultGivenBack, found.Single().Reason);
        var warning = PublicGrants.Describe(found);
        StringAssert.Contains(warning, "schema public: every role can look up the objects in it, and use each one its own privileges allow.");
        StringAssert.Contains(warning, "REVOKE USAGE ON SCHEMA \"public\" FROM PUBLIC;");
    }

    [TestMethod]
    public void AGrantTheProjectAddsSaysWhatEveryRoleGets()
    {
        var found = PublicGrants.Find(Batch(Objects, Objects + "GRANT SELECT ON app.t TO PUBLIC;"), Build(Objects));

        var warning = PublicGrants.Describe(found);
        StringAssert.Contains(warning, "The project grants PUBLIC a privilege on something the database already has:");
        StringAssert.Contains(warning, "table app.t: every role gets SELECT.");
        StringAssert.Contains(warning, "remove the GRANT ... TO PUBLIC from the project");
    }

    private static IReadOnlyList<string> Find(string liveSql, string projectSql)
        => PublicGrants.Find(Batch(liveSql, projectSql), Build(liveSql)).Select(static grant => grant.Statement).ToArray();

    private static OperationBatch Batch(string liveSql, string projectSql)
    {
        var live = Build(liveSql);
        var project = Build(projectSql);
        return new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

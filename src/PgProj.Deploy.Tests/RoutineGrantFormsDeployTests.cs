using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-429: <c>GRANT ... ON ROUTINE</c> is deployed as the grant written for the routine's kind, and <c>GRANT ... ON ALL PROCEDURES|ROUTINES IN SCHEMA</c> as written,
/// after the routines it covers, as <c>ON ALL FUNCTIONS IN SCHEMA</c> is.
/// </summary>
[TestClass]
public sealed class RoutineGrantFormsDeployTests
{
    private const string Base = "CREATE SCHEMA app; ";
    private const string Routines = "CREATE PROCEDURE app.tidy(a integer) LANGUAGE sql AS $$ SELECT 1 $$; CREATE FUNCTION app.f(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT a $$;";

    [TestMethod]
    [DataRow("GRANT EXECUTE ON ROUTINE app.tidy TO app_reader;", "GRANT EXECUTE ON PROCEDURE app.tidy(pg_catalog.int4) TO app_reader;")]
    [DataRow("GRANT EXECUTE ON ROUTINE app.tidy(integer) TO app_reader;", "GRANT EXECUTE ON PROCEDURE app.tidy(integer) TO app_reader;")]
    [DataRow("GRANT EXECUTE ON ROUTINE app.f(integer), app.tidy(integer) TO app_reader;", "GRANT EXECUTE ON FUNCTION app.f(integer) TO app_reader; GRANT EXECUTE ON PROCEDURE app.tidy(integer) TO app_reader;")]
    [DataRow("REVOKE EXECUTE ON ROUTINE app.f(integer) FROM PUBLIC;", "REVOKE EXECUTE ON FUNCTION app.f(integer) FROM PUBLIC;")]
    public void AGrantOnARoutineDeploysWhatTheGrantForItsKindDeploys(string onRoutine, string forItsKind)
    {
        var routine = DependencyOrderAssert.Statements(DatabaseModel.Empty, DependencyOrderAssert.Build(Base + onRoutine + " " + Routines));
        var kind = DependencyOrderAssert.Statements(DatabaseModel.Empty, DependencyOrderAssert.Build(Base + forItsKind + " " + Routines));

        CollectionAssert.AreEqual(kind, routine, string.Join("\n---\n", routine));
        Assert.DoesNotContain("ON ROUTINE", string.Join("\n", routine));
    }

    [TestMethod]
    [DataRow("PROCEDURES")]
    [DataRow("ROUTINES")]
    public void AGrantOnAllProceduresOrRoutinesComesAfterTheProcedure(string kind)
    {
        var grant = $"GRANT EXECUTE ON ALL {kind} IN SCHEMA app TO app_reader;";
        DependencyOrderAssert.CreatedBefore(Base, grant + " " + Routines, "CREATE OR REPLACE PROCEDURE", "GRANT ");

        var statements = DependencyOrderAssert.Statements(DatabaseModel.Empty, DependencyOrderAssert.Build(Base + grant + " " + Routines));
        // EXECUTE is every privilege a routine has, so it is written ALL PRIVILEGES, as for ALL FUNCTIONS.
        CollectionAssert.Contains(statements, $"GRANT ALL PRIVILEGES ON ALL {kind} IN SCHEMA \"app\" TO \"app_reader\";", string.Join("\n---\n", statements));
    }
}

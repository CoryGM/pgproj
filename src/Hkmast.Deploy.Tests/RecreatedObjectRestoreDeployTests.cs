// G-459 (package P3)
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// An object dropped and created again comes back owned by the role that deploys and without its privileges (G-103, G-116, G-146, G-87): a view or routine keeps the
/// owner it had when that was another role, an owner the project states is set again, and what the database had when the project leaves grants out is given back,
/// each with its reason. A <c>REVOKE ... FROM PUBLIC</c> the project removes does not come back.
/// </summary>
[TestClass]
public sealed class RecreatedObjectRestoreDeployTests
{
    [TestMethod]
    public void AMaterializedViewCreatedAgainKeepsTheOwnerItHad()
    {
        var live = Build("CREATE TABLE public.t (a int, b int); CREATE MATERIALIZED VIEW public.mv AS SELECT a FROM public.t;");
        live.LiveOwners = new Dictionary<string, string> { ["public.mv"] = "app_owner" };
        live.ConnectedRole = "deployer";

        var batch = Batch(live, Build("CREATE TABLE public.t (a int, b int); CREATE MATERIALIZED VIEW public.mv AS SELECT b FROM public.t;"));
        var statements = Statements(batch);

        CollectionAssert.AreEqual(
            new[] { "ALTER MATERIALIZED VIEW \"public\".\"mv\" OWNER TO \"app_owner\";" },
            statements.Where(static statement => statement.Contains("OWNER TO", StringComparison.Ordinal)).ToArray(),
            Show(statements));
        Assert.AreEqual("public.mv keeps the owner it had (app_owner).", ReasonOf(batch, "ALTER MATERIALIZED VIEW"));
    }

    [TestMethod]
    public void AProcedureCreatedAgainKeepsTheOwnerItHad()
    {
        var live = Build("CREATE SCHEMA s; CREATE PROCEDURE s.p(a int) LANGUAGE sql AS $$ SELECT 1 $$;");
        live.LiveOwners = new Dictionary<string, string> { ["s.p(int4)"] = "app_owner" };
        live.ConnectedRole = "deployer";

        var batch = Batch(live, Build("CREATE SCHEMA s; CREATE PROCEDURE s.p(b int) LANGUAGE sql AS $$ SELECT 1 $$;"));

        Assert.AreEqual("ALTER PROCEDURE \"s\".\"p\"(int) OWNER TO \"app_owner\";", Statements(batch)[^1]);
        Assert.AreEqual("s.p(int4) keeps the owner it had (app_owner).", batch.Operations[^1].Reason);
    }

    [TestMethod]
    public void AFunctionCreatedAgainHasTheOwnerTheProjectStatesSetAgain()
    {
        const string Owner = " ALTER FUNCTION s.f(int) OWNER TO r;";

        var batch = Batch("CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS int LANGUAGE sql AS $$ SELECT x $$;" + Owner,
            "CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS bigint LANGUAGE sql AS $$ SELECT x $$;" + Owner);

        Assert.AreEqual("ALTER FUNCTION \"s\".\"f\"(int) OWNER TO \"r\";", Statements(batch)[^1]);
        Assert.AreEqual("s.f(int4) was dropped and recreated above; its owner is set again.", batch.Operations[^1].Reason);
    }

    [TestMethod]
    public void ATypeOrProcedureCreatedAgainGetsBackThePrivilegesItHad_WhenGrantsAreNotModeled()
    {
        var live = Build("CREATE TYPE public.e AS ENUM ('a', 'b'); CREATE SCHEMA s; CREATE PROCEDURE s.p(a int) LANGUAGE sql AS $$ SELECT 1 $$;");
        live.UnmodeledPrivileges =
        [
            new UnmodeledPrivilege("type", "public", "e", "GRANT USAGE ON TYPE public.e TO app"),
            new UnmodeledPrivilege("procedure", "s", "p", "GRANT EXECUTE ON PROCEDURE s.p(int) TO app"),
        ];

        var batch = Batch(live, Build("CREATE TYPE public.e AS ENUM ('b', 'a'); CREATE SCHEMA s; CREATE PROCEDURE s.p(b int) LANGUAGE sql AS $$ SELECT 1 $$;"));
        var statements = Statements(batch);

        var type = statements.IndexOf("GRANT USAGE ON TYPE public.e TO app;");
        var procedure = statements.IndexOf("GRANT EXECUTE ON PROCEDURE s.p(int) TO app;");
        Assert.IsTrue(type > IndexOf(statements, "CREATE TYPE \"public\".\"e\"") && procedure > IndexOf(statements, "CREATE OR REPLACE PROCEDURE \"s\".\"p\""), Show(statements));
        Assert.AreEqual("public.e was dropped and recreated above; this privilege it had is restored (grants are not modeled).", batch.Operations[type].Reason);
        Assert.AreEqual("s.p(int4) was dropped and recreated above; this privilege it had is restored (grants are not modeled).", batch.Operations[procedure].Reason);
    }

    [TestMethod]
    public void ARevokeFromPublicTheProjectRemovesIsNotPutBackOnTheRoutineCreatedAgain()
    {
        var statements = Statements("CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS int LANGUAGE sql AS $$ SELECT x $$; REVOKE EXECUTE ON FUNCTION s.f(int) FROM PUBLIC;",
            "CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS bigint LANGUAGE sql AS $$ SELECT x $$;");

        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("REVOKE", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void ALiveGrantTheProjectCoversWithAnotherIsNotGivenAgain()
    {
        // The project's schema-wide grant covers the live grant on the view, so the diff keeps the live one; the view created again gets the project's.
        const string Sql = "CREATE TABLE public.t (a int, b int); CREATE MATERIALIZED VIEW public.mv AS SELECT a FROM public.t;";

        var statements = Statements(Sql + " GRANT SELECT ON public.mv TO app;",
            Sql.Replace("SELECT a FROM", "SELECT b FROM", StringComparison.Ordinal) + " GRANT SELECT ON ALL TABLES IN SCHEMA public TO app;");

        CollectionAssert.AreEqual(
            new[] { "GRANT SELECT ON ALL TABLES IN SCHEMA \"public\" TO \"app\";" },
            statements.Where(static statement => statement.StartsWith("GRANT", StringComparison.Ordinal)).ToArray(),
            Show(statements));
    }
}

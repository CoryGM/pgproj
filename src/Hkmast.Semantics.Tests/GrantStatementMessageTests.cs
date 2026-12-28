// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What a privilege statement becomes (G-65, G-337, G-338, G-341, G-426, G-429): the grants it declares and their keys, the privileges written as the
/// object's full set read as <c>ALL PRIVILEGES</c> (G-61), and the words of each warning and error for what is not modeled or cannot be resolved.
/// </summary>
[TestClass]
public sealed class GrantStatementMessageTests
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TABLE app.t (a int, b int);
        CREATE SEQUENCE app.s;
        CREATE TYPE app.ty AS ENUM ('x');
        CREATE FUNCTION app.f(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE FUNCTION app.f2(a integer, b text) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE FUNCTION app.ov(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE FUNCTION app.ov(a text) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE PROCEDURE app.p(a integer) LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE FOREIGN DATA WRAPPER w;
        CREATE SERVER srv FOREIGN DATA WRAPPER w;

        """;

    private const string NotModeledRevoke = "REVOKE is not modeled and is ignored: a project states the privileges it wants with GRANT, and hkmast revokes the rest.";

    [TestMethod]
    [DataRow("GRANT SELECT ON app.t TO CURRENT_USER;", "A GRANT statement uses grantee ROLESPEC_CURRENT_USER, which is not modeled; that part is ignored.")]
    [DataRow("ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO CURRENT_USER;", "A ALTER DEFAULT PRIVILEGES statement uses grantee ROLESPEC_CURRENT_USER, which is not modeled; that part is ignored.")]
    [DataRow("GRANT bob TO CURRENT_USER;", "A GRANT role statement uses grantee ROLESPEC_CURRENT_USER, which is not modeled; that part is ignored.")]
    [DataRow("ALTER DEFAULT PRIVILEGES GRANT SELECT ON LARGE OBJECTS TO bob;", "ALTER DEFAULT PRIVILEGES ... ON LARGEOBJECTS is recognized but not modeled; the statement is ignored.")]
    [DataRow("REVOKE USAGE (a) ON TYPE app.ty FROM PUBLIC;", NotModeledRevoke)]
    [DataRow("REVOKE SELECT ON TYPE app.ty FROM PUBLIC;", NotModeledRevoke)]
    [DataRow("REVOKE SELECT ON SCHEMA public FROM PUBLIC;", NotModeledRevoke)]
    public void AStatementPartlyOrWhollyNotModeledIsOneWarningThatSaysSo(string statement, string message)
    {
        // Act
        var model = Build(statement);

        // Assert: PostgreSQL refuses a privilege a type or schema does not have, or a column list on a type; hkmast reads none of them as a revoked default.
        Assert.IsEmpty(model.Grants, string.Join(", ", model.Grants.Keys));
        var warning = model.Diagnostics.Single();
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual(message, warning.Message);
    }

    [TestMethod]
    public void ARevokeOfAllOnATypeFromPublicAndAnotherRoleReadsOnlyPublicsPart()
    {
        // Act
        var model = Build("REVOKE ALL ON TYPE app.ty FROM PUBLIC, bob, carol;");

        // Assert
        Assert.AreEqual("app.type:app.ty->PUBLIC:ALL_PRIVILEGES:revokes_default", model.Grants.Values.Single().Key);
        Assert.AreEqual(
            "REVOKE ... FROM bob, carol is not modeled and is ignored: a project states the privileges it wants with GRANT, and hkmast revokes the rest. Only REVOKE ... FROM PUBLIC is read on a type, domain, function, or procedure, on the public schema, and in ALTER DEFAULT PRIVILEGES on types and functions.",
            model.Diagnostics.Single().Message);
    }

    [TestMethod]
    public void ARevokeOfAllOnThePublicSchemaAndAnotherFromPublicAndAnotherRoleReadsOnlyThePublicSchemasDefaults()
    {
        // Act
        var model = Build("REVOKE ALL ON SCHEMA public, app, other FROM PUBLIC, bob, carol;");

        // Assert
        CollectionAssert.AreEquivalent(
            new[] { "public.schema:public->PUBLIC:USAGE:revokes_default", "public.schema:public->PUBLIC:CREATE:revokes_default" },
            model.Grants.Keys.ToArray());
        CollectionAssert.AreEqual(
            new[]
            {
                "REVOKE ... ON SCHEMA app, other FROM PUBLIC is not modeled and is ignored: PUBLIC has no privilege on a schema other than public unless a project grants it, and a project states the privileges it wants with GRANT. Only the public schema's part of the statement is read.",
                "REVOKE ... FROM bob, carol is not modeled and is ignored: a project states the privileges it wants with GRANT, and hkmast revokes the rest. Only REVOKE ... FROM PUBLIC is read on the public schema.",
            },
            model.Diagnostics.Select(static d => d.Message).ToArray());
    }

    [TestMethod]
    public void AGrantsKeyListsItsPrivilegesSortedAndSaysWhetherItCarriesTheGrantOption()
    {
        // Act
        var grant = Build("GRANT UPDATE, SELECT ON app.t TO bob WITH GRANT OPTION;").Grants.Values.Single();

        // Assert: the key sorts them, the grant keeps them as written (G-112).
        Assert.AreEqual("app.table:app.t->bob:SELECT,UPDATE:grant_option", grant.Key);
        CollectionAssert.AreEqual(new[] { "UPDATE", "SELECT" }, grant.Privileges.ToArray());
        Assert.IsEmpty(grant.ObjectArgumentTypes, "a table has no argument types");
    }

    [TestMethod]
    public void AColumnGrantsKeyListsItsColumnsSorted()
    {
        // Act
        var keys = Build("GRANT UPDATE (b, a), SELECT (b, a) ON app.t TO bob;").Grants.Keys.ToArray();

        // Assert
        CollectionAssert.AreEquivalent(new[] { "app.table:app.t->bob:UPDATE:columns=a,b", "app.table:app.t->bob:SELECT:columns=a,b" }, keys);
    }

    [TestMethod]
    public void ARuleThatRevokesPublicsDefaultSaysSoInItsKey()
    {
        // Act
        var grant = Build("ALTER DEFAULT PRIVILEGES FOR ROLE r REVOKE EXECUTE ON FUNCTIONS FROM PUBLIC;").Grants.Values.Single();

        // Assert
        Assert.AreEqual("default functions->PUBLIC:ALL_PRIVILEGES:for_role=r:revokes_default", grant.Key);
        Assert.IsTrue(grant.RevokesDefault);
    }

    [TestMethod]
    [DataRow("GRANT USAGE ON FOREIGN DATA WRAPPER w TO bob;", "foreign data wrapper:w")]
    [DataRow("GRANT USAGE ON FOREIGN SERVER srv TO bob;", "server:srv")]
    [DataRow("GRANT USAGE ON TYPE app.ty TO bob;", "type:app.ty")]
    [DataRow("ALTER DEFAULT PRIVILEGES GRANT USAGE ON TYPES TO bob;", "default types")]
    [DataRow("GRANT SELECT, UPDATE, USAGE ON SEQUENCE app.s TO bob;", "sequence:app.s")]
    [DataRow("GRANT usage, select, update ON SEQUENCE app.s TO bob;", "sequence:app.s")]
    [DataRow("GRANT DELETE, INSERT, REFERENCES, SELECT, TRIGGER, TRUNCATE, UPDATE ON app.t TO bob;", "table:app.t")]
    [DataRow("GRANT DELETE, INSERT, REFERENCES, SELECT, TRIGGER, TRUNCATE, UPDATE, MAINTAIN ON app.t TO bob;", "table:app.t")]
    [DataRow("GRANT CREATE, USAGE ON SCHEMA app TO bob;", "schema:app")]
    public void PrivilegesThatAreTheObjectsFullSetAreAllPrivileges(string statement, string objectKey)
    {
        // Act
        var grant = Build(statement).Grants.Values.Single();

        // Assert
        Assert.AreEqual(objectKey, grant.ObjectKey);
        CollectionAssert.AreEqual(new[] { "ALL PRIVILEGES" }, grant.Privileges.ToArray());
    }

    [TestMethod]
    [DataRow("GRANT SELECT, UPDATE ON SEQUENCE app.s TO bob;", "SELECT,UPDATE")]
    [DataRow("GRANT SELECT, MAINTAIN ON app.t TO bob;", "SELECT,MAINTAIN")]
    [DataRow("GRANT USAGE ON SCHEMA app TO bob;", "USAGE")]
    public void PrivilegesShortOfTheFullSetStayAsWritten(string statement, string privileges)
    {
        // Act
        var grant = Build(statement).Grants.Values.Single();

        // Assert
        Assert.AreEqual(privileges, string.Join(",", grant.Privileges));
    }

    [TestMethod]
    public void AGrantKindIsGrant()
    {
        // Act / Assert
        Assert.AreEqual("Grant", Build("GRANT USAGE ON SCHEMA app TO bob;").Grants.Values.Single().Kind);
    }

    [TestMethod]
    [DataRow("GRANT EXECUTE ON FUNCTION app.nope TO bob;", SemanticDiagnosticSeverity.Warning, "GRANT ... ON FUNCTION app.nope names no function the project declares, and has no argument list, so it is ignored: write the argument types (app.nope(...)) to grant on a routine the project does not declare.")]
    [DataRow("REVOKE EXECUTE ON FUNCTION app.nope FROM PUBLIC;", SemanticDiagnosticSeverity.Warning, "REVOKE ... ON FUNCTION app.nope names no function the project declares, and has no argument list, so it is ignored: write the argument types (app.nope(...)) to grant on a routine the project does not declare.")]
    [DataRow("GRANT EXECUTE ON FUNCTION nope TO bob;", SemanticDiagnosticSeverity.Warning, "GRANT ... ON FUNCTION public.nope names no function the project declares, and has no argument list, so it is ignored: write the argument types (public.nope(...)) to grant on a routine the project does not declare.")]
    [DataRow("GRANT EXECUTE ON ROUTINE app.nope(int, text) TO bob;", SemanticDiagnosticSeverity.Warning, "GRANT ... ON ROUTINE app.nope(pg_catalog.int4, text) names no routine the project declares, so it is ignored: write ON FUNCTION or ON PROCEDURE to grant on a routine the project does not declare.")]
    [DataRow("GRANT EXECUTE ON FUNCTION app.p TO bob;", SemanticDiagnosticSeverity.Error, "GRANT ... ON FUNCTION app.p: could not find a function named \"app.p\", so PostgreSQL refuses it. Write the argument types, or ON PROCEDURE for a procedure.")]
    [DataRow("GRANT EXECUTE ON PROCEDURE app.ov TO bob;", SemanticDiagnosticSeverity.Error, "GRANT ... ON PROCEDURE app.ov: could not find a procedure named \"app.ov\", so PostgreSQL refuses it. Write the argument types, or ON FUNCTION for a function.")]
    [DataRow("GRANT EXECUTE ON FUNCTION app.ov TO bob;", SemanticDiagnosticSeverity.Error, "GRANT ... ON FUNCTION app.ov: function name \"app.ov\" is not unique, so PostgreSQL refuses it. Write the argument types, or ON PROCEDURE for a procedure.")]
    [DataRow("GRANT EXECUTE ON ROUTINE app.ov TO bob;", SemanticDiagnosticSeverity.Error, "GRANT ... ON ROUTINE app.ov: routine name \"app.ov\" is not unique, so PostgreSQL refuses it. Write the argument types.")]
    public void ARoutineThatCannotBeResolvedIsADiagnosticThatSaysWhatToWrite(string statement, SemanticDiagnosticSeverity severity, string message)
    {
        // Act
        var model = Build(statement);

        // Assert
        Assert.IsEmpty(model.Grants);
        var diagnostic = model.Diagnostics.Single();
        Assert.AreEqual(severity, diagnostic.Severity);
        Assert.AreEqual(message, diagnostic.Message);
        Assert.AreEqual("GrantRoutineResolution", diagnostic.Source);
    }

    [TestMethod]
    public void ARoutineNamedWithSeveralArgumentTypesIsFoundByThemAll()
    {
        // Act
        var grant = Build("GRANT EXECUTE ON ROUTINE app.f2(int, text) TO bob;").Grants.Values.Single();

        // Assert
        Assert.AreEqual("function:app.f2(int4,text)", grant.ObjectKey);
    }

    [TestMethod]
    public void OneTargetWithoutArgumentsInAListIsResolvedAndTheOthersKeepTheirs()
    {
        // Act
        var model = Build("GRANT EXECUTE ON FUNCTION app.f(int), app.f2 TO bob;");

        // Assert
        CollectionAssert.AreEquivalent(new[] { "function:app.f(int4)", "function:app.f2(int4,text)" }, model.Grants.Values.Select(static g => g.ObjectKey).ToArray());
        Assert.IsEmpty(model.Diagnostics);
    }

    private static DatabaseModel Build(string statement)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Objects + statement)]);
}

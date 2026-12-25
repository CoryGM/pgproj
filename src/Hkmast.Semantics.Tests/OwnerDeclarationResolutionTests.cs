// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-146: how an <c>ALTER ... OWNER TO</c> finds its object, what the owner node it makes holds, and what the warning for one it cannot find says.
/// </summary>
[TestClass]
public sealed class OwnerDeclarationResolutionTests
{
    [TestMethod]
    public void AnOwnerNodeIsNamedForItsKindAndObjectAndHoldsBoth()
    {
        // Act
        var owner = Build("CREATE SCHEMA app; CREATE TABLE app.t (id int); ALTER TABLE app.t OWNER TO r;").Owners.Values.Single();

        // Assert
        Assert.AreEqual("owner:table:app.t", owner.Key);
        Assert.AreEqual("table app.t", owner.Name);
        Assert.AreEqual("table", owner.ObjectKind);
        Assert.AreEqual("app.t", owner.ObjectKey);
        Assert.AreEqual("t", owner.ObjectName);
        Assert.AreEqual("app", owner.SchemaName);
        Assert.AreEqual("r", owner.OwnerRole);
    }

    [TestMethod]
    public void AnOwnerKeyCarriesItsKindUnlessTheObjectKeyStartsWithTheKindAndAColon()
    {
        // Act: a schema named "tables" is not a key that starts with the kind "table".
        var model = Build("CREATE SCHEMA tables; CREATE TABLE tables.t (id int); ALTER TABLE tables.t OWNER TO r; CREATE FOREIGN DATA WRAPPER w; ALTER FOREIGN DATA WRAPPER w OWNER TO r;");

        // Assert
        CollectionAssert.AreEquivalent(new[] { "owner:table:tables.t", "owner:foreign data wrapper:w" }, model.Owners.Keys.ToArray());
        Assert.AreEqual("owner:schema:schemata", OwnerKeys.Create("schema", "schemata"));
        Assert.AreEqual("owner:server:s", OwnerKeys.Create("server", "server:s"));
    }

    [TestMethod]
    public void AForeignDataWrappersOwnerIsOfThatKind()
    {
        // Act
        var owner = Build("CREATE FOREIGN DATA WRAPPER w; ALTER FOREIGN DATA WRAPPER w OWNER TO r;").Owners.Values.Single();

        // Assert
        Assert.AreEqual("foreign data wrapper", owner.ObjectKind);
        Assert.AreEqual("foreign data wrapper:w", owner.ObjectKey);
        Assert.IsNull(owner.SchemaName);
    }

    [TestMethod]
    public void AnOwnerDefinitionStatesNothingUntilItIsGivenIt()
    {
        // Act
        var owner = new OwnerDefinition("owner:table:app.t", "table app.t");

        // Assert: a definition read from a database sets each; one that has not been says nothing.
        Assert.AreEqual(string.Empty, owner.ObjectKind);
        Assert.AreEqual(string.Empty, owner.ObjectKey);
        Assert.AreEqual(string.Empty, owner.ObjectName);
        Assert.AreEqual(string.Empty, owner.OwnerRole);
        Assert.AreEqual("Owner", owner.Kind);
    }

    [TestMethod]
    public void TheExtensionAnExtensionTypeStandsForHasNoOwnerToState()
    {
        // Act: the extension's own entry, which has no schema, is not a type whose owner can be set.
        var model = Build("CREATE EXTENSION citext; ALTER TYPE citext OWNER TO r;");

        // Assert
        Assert.IsEmpty(model.Owners);
    }

    [TestMethod]
    public void TheWarningForAnOwnerOfNothingIsPlacedAtTheStatement()
    {
        // Arrange
        var tree = new PgQueryParser().Parse("CREATE SCHEMA app;\nCREATE TABLE app.t (id int);\nALTER TABLE app.nope OWNER TO r;") with { FilePath = "owners.sql" };

        // Act
        var model = new SemanticPipeline().Execute([tree]);

        // Assert
        var warning = model.Diagnostics.Single(static d => d.Source == "OwnerDeclarations");
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual("ALTER TABLE app.nope OWNER TO r: the project does not declare it, so the owner is ignored.", warning.Message);
        Assert.AreEqual("owners.sql", warning.Location?.FilePath);
        Assert.AreEqual(3, warning.Location?.Line);
    }

    [TestMethod]
    [DataRow("ALTER MATERIALIZED VIEW app.nope OWNER TO r;", "ALTER MATERIALIZED VIEW app.nope OWNER TO r")]
    [DataRow("ALTER EVENT TRIGGER nope OWNER TO r;", "ALTER EVENT TRIGGER nope OWNER TO r")]
    [DataRow("ALTER TEXT SEARCH DICTIONARY app.nope OWNER TO r;", "ALTER TEXT SEARCH DICTIONARY app.nope OWNER TO r")]
    [DataRow("ALTER TEXT SEARCH CONFIGURATION app.nope OWNER TO r;", "ALTER TEXT SEARCH CONFIGURATION app.nope OWNER TO r")]
    public void TheWarningForAnOwnerOfNothingNamesTheStatementAsWritten(string statement, string expected)
    {
        // Act
        var model = Build("CREATE SCHEMA app; " + statement);

        // Assert
        var warning = model.Diagnostics.Single(static d => d.Source == "OwnerDeclarations");
        Assert.AreEqual(expected + ": the project does not declare it, so the owner is ignored.", warning.Message);
    }

    [TestMethod]
    public void AnOwnerWithNoRoleIsNotModeled()
    {
        // Arrange: the parser leaves out OWNER TO CURRENT_USER; a statement handed in without a role is left out the same way.
        var objects = new PgQueryParser().Parse("CREATE SCHEMA app; CREATE TABLE app.t (id int);");
        var owner = new SqlSyntaxTree(string.Empty, null, [], [new OwnerNode("Table", "app", "t", null)], []);

        // Act
        var model = new SemanticPipeline().Execute([objects, owner]);

        // Assert
        Assert.IsEmpty(model.Owners);
        Assert.IsFalse(model.Diagnostics.Any(static d => d.Source == "OwnerDeclarations"));
    }

    [TestMethod]
    public void AnOwnerStatementWithNoObjectNameIsAWarningAndIsIgnored()
    {
        // Arrange
        var objects = new PgQueryParser().Parse("CREATE SCHEMA app; CREATE TABLE app.t (id int);");
        var owner = new SqlSyntaxTree(string.Empty, null, [], [new OwnerNode("Table", "app", null, "r")], []);

        // Act
        var model = new SemanticPipeline().Execute([objects, owner]);

        // Assert
        Assert.IsEmpty(model.Owners);
        Assert.AreEqual("ALTER TABLE app. OWNER TO r: the project does not declare it, so the owner is ignored.", model.Diagnostics.Single(static d => d.Source == "OwnerDeclarations").Message);
    }

    [TestMethod]
    public void ARoutineWrittenWithoutArgumentsInAnotherSchemaIsNotFound()
    {
        // Act
        var model = Build("CREATE SCHEMA a; CREATE SCHEMA b; CREATE FUNCTION a.f() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$; ALTER FUNCTION b.f OWNER TO r;");

        // Assert
        Assert.IsEmpty(model.Owners);
        Assert.AreEqual("ALTER FUNCTION b.f OWNER TO r: the project does not declare it, so the owner is ignored.", model.Diagnostics.Single(static d => d.Source == "OwnerDeclarations").Message);
    }

    [TestMethod]
    public void ARoutineWrittenWithoutSchemaOrArgumentsIsFound()
    {
        // Act
        var model = Build("CREATE FUNCTION public.f() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$; ALTER FUNCTION f OWNER TO r;");

        // Assert
        Assert.AreEqual("public.f()", model.Owners.Values.Single().ObjectKey);
    }

    [TestMethod]
    public void ARoutineWrittenWithArgumentTypesThatNoOverloadHasIsAWarning()
    {
        // Act
        var model = Build("CREATE FUNCTION public.f(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT a $$; ALTER FUNCTION f(text) OWNER TO r;");

        // Assert
        Assert.IsEmpty(model.Owners);
        Assert.AreEqual(1, model.Diagnostics.Count(static d => d.Source == "OwnerDeclarations"));
    }

    [TestMethod]
    public void AnOverloadIsFoundByTheExactCaseOfItsArgumentTypes()
    {
        // Act: "Mood" and mood are two types (G-206), so f(app.mood) is the second overload, not the first.
        var model = Build("""
            CREATE SCHEMA app;
            CREATE TYPE app."Mood" AS ENUM ('a');
            CREATE TYPE app.mood AS ENUM ('b');
            CREATE FUNCTION app.f(x app."Mood") RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
            CREATE FUNCTION app.f(x app.mood) RETURNS integer LANGUAGE sql AS $$ SELECT 2 $$;
            ALTER FUNCTION app.f(app.mood) OWNER TO r;
            """);

        // Assert
        var owner = model.Owners.Values.Single();
        Assert.AreEqual("app.f(app.mood)", owner.ObjectKey);
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

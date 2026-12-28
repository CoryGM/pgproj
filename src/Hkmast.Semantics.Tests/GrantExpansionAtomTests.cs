// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-65: the atoms a grant stands for (one privilege on one object for one grantee), which is what <c>diff</c> compares; what the default-privilege rules of a
/// project tolerate (G-339); and which of the live owners' privileges are kept once the project's owners are set (G-448).
/// </summary>
[TestClass]
public sealed class GrantExpansionAtomTests
{
    private const string Objects = """
        CREATE SCHEMA app;
        CREATE TABLE app.t (a int, b int);
        CREATE TABLE app.u (a int);
        CREATE SEQUENCE app.s;
        CREATE TYPE app.ty AS ENUM ('x');
        CREATE FUNCTION app.f(a integer) RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE PROCEDURE app.p(a integer) LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE AGGREGATE app.agg(integer) (SFUNC = int4pl, STYPE = integer);
        CREATE FOREIGN DATA WRAPPER w;
        CREATE SERVER srv FOREIGN DATA WRAPPER w;

        """;

    [TestMethod]
    [DataRow("GRANT ALL (a) ON app.t TO bob;", "column:app.t.a bob INSERT|column:app.t.a bob REFERENCES|column:app.t.a bob SELECT|column:app.t.a bob UPDATE")]
    [DataRow("GRANT ALL ON SEQUENCE app.s TO bob;", "sequence:app.s bob SELECT|sequence:app.s bob UPDATE|sequence:app.s bob USAGE")]
    [DataRow("GRANT ALL ON ALL SEQUENCES IN SCHEMA app TO bob;", "sequence:app.s bob SELECT|sequence:app.s bob UPDATE|sequence:app.s bob USAGE")]
    [DataRow("GRANT ALL ON FOREIGN DATA WRAPPER w TO bob;", "foreign data wrapper:w bob USAGE")]
    [DataRow("GRANT ALL ON FOREIGN SERVER srv TO bob;", "server:srv bob USAGE")]
    [DataRow("GRANT EXECUTE ON FUNCTION app.f(int) TO bob;", "function:app.f(int4) bob EXECUTE")]
    [DataRow("GRANT EXECUTE ON PROCEDURE app.p(int) TO bob;", "procedure:app.p(int4) bob EXECUTE")]
    [DataRow("GRANT ALL ON TYPE app.ty TO bob;", "type:app.ty bob USAGE")]
    [DataRow("ALTER DEFAULT PRIVILEGES GRANT ALL ON SEQUENCES TO bob;", "default sequences bob SELECT|default sequences bob UPDATE|default sequences bob USAGE")]
    [DataRow("ALTER DEFAULT PRIVILEGES GRANT ALL ON FUNCTIONS TO bob;", "default functions bob EXECUTE")]
    [DataRow("ALTER DEFAULT PRIVILEGES GRANT ALL ON TYPES TO bob;", "default types bob USAGE")]
    [DataRow("ALTER DEFAULT PRIVILEGES GRANT ALL ON SCHEMAS TO bob;", "default schemas bob CREATE|default schemas bob USAGE")]
    [DataRow("ALTER DEFAULT PRIVILEGES GRANT ALL ON TABLES TO bob;", "default tables bob DELETE|default tables bob INSERT|default tables bob REFERENCES|default tables bob SELECT|default tables bob TRIGGER|default tables bob TRUNCATE|default tables bob UPDATE")]
    public void AGrantExpandsToEachPrivilegeOfItsObjectsFullSet(string statement, string atoms)
    {
        // Act
        var model = Build(Objects + statement);

        // Assert
        Assert.AreEqual(atoms, string.Join("|", Atoms(model)));
    }

    [TestMethod]
    public void AGrantWithoutAGranteeOrObjectStandsForNothing()
    {
        // Arrange
        var model = Build(Objects + "GRANT USAGE ON SCHEMA app TO bob;");
        var grant = model.Grants.Values.Single();

        // Act / Assert
        Assert.AreEqual(1, GrantExpansion.Expand(grant, model).Count);
        Assert.IsEmpty(GrantExpansion.Expand(grant with { Grantee = " " }, model));
        Assert.IsEmpty(GrantExpansion.Expand(grant with { ObjectKey = string.Empty }, model));
    }

    [TestMethod]
    public void AllPrivilegesAnywhereInTheListIsTheFullSet()
    {
        // Arrange
        var model = Build(Objects + "GRANT USAGE ON SCHEMA app TO bob;");
        var grant = model.Grants.Values.Single() with { Privileges = ["USAGE", "ALL PRIVILEGES"] };

        // Act / Assert
        CollectionAssert.AreEqual(new[] { "CREATE", "USAGE" }, GrantExpansion.Expand(grant, model).Select(static atom => atom.Privilege).ToArray());
    }

    [TestMethod]
    public void NullArgumentsAreRefused()
    {
        // Arrange
        var model = Build(Objects + "GRANT USAGE ON SCHEMA app TO bob;");
        var grant = model.Grants.Values.Single();

        // Act / Assert
        Assert.AreEqual("grant", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.Expand(null!, model)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.Expand(grant, null!)).ParamName);
        Assert.AreEqual("objectKey", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.DefaultPrivilegeKind(null!)).ParamName);
        Assert.AreEqual("project", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.RevokesDefaultByRule(null!, "type:app.ty")).ParamName);
        Assert.AreEqual("objectKey", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.RevokesDefaultByRule(model, null!)).ParamName);
        Assert.AreEqual("project", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.DefaultPrivilegeTolerance(null!)).ParamName);
        Assert.AreEqual("ownerPrivileges", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.KeptOwnerPrivileges(null!, model)).ParamName);
        Assert.AreEqual("project", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.KeptOwnerPrivileges(new HashSet<GrantAtom>(), null!)).ParamName);
        Assert.AreEqual("aggregate", Assert.ThrowsExactly<ArgumentNullException>(() => GrantExpansion.RoutineObjectName((AggregateDefinition)null!)).ParamName);
    }

    [TestMethod]
    [DataRow("default tables in schema:app", "tables")]
    [DataRow("default types", "types")]
    [DataRow("types", "types")]
    [DataRow("schemas in schema:app", "schemas")]
    public void ADefaultPrivilegeRulesKindIsTheWordAfterDefault(string objectKey, string kind)
    {
        // Act / Assert
        Assert.AreEqual(kind, GrantExpansion.DefaultPrivilegeKind(objectKey));
    }

    [TestMethod]
    public void ARoutineWhoseSignatureIsNotKnownIsNamedWithNoArguments()
    {
        // Arrange
        var function = Build(Objects).Functions.Values.Single() with { Signature = null };

        // Act / Assert
        Assert.AreEqual("f()", GrantExpansion.RoutineObjectName(function));
    }

    [TestMethod]
    public void ARuleOnSequencesOrTypesToleratesTheirOwnPrivileges()
    {
        // Arrange
        var tolerated = GrantExpansion.DefaultPrivilegeTolerance(Build(Objects + "ALTER DEFAULT PRIVILEGES GRANT ALL ON SEQUENCES TO bob; ALTER DEFAULT PRIVILEGES GRANT ALL ON TYPES TO amy;"));

        // Act / Assert
        Assert.IsTrue(tolerated(new GrantAtom("sequence:app.s", "bob", "USAGE", false)));
        Assert.IsTrue(tolerated(new GrantAtom("type:app.ty", "amy", "USAGE", false)));
        Assert.IsFalse(tolerated(new GrantAtom("type:app.ty", "bob", "USAGE", false)));
    }

    [TestMethod]
    public void ARulesOwnAtomIsNotAnObjectARuleTolerates()
    {
        // Arrange
        var tolerated = GrantExpansion.DefaultPrivilegeTolerance(Build(Objects + "ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO bob;"));

        // Act / Assert: an atom of a rule has no object kind before a colon.
        Assert.IsTrue(tolerated(new GrantAtom("table:app.t", "bob", "SELECT", false)));
        Assert.IsFalse(tolerated(new GrantAtom("default tables", "bob", "SELECT", false)));
    }

    [TestMethod]
    public void ARoutinesOwnerStatedByTheProjectTakesTheOldOwnersPrivilegesOnIt()
    {
        // Arrange
        var project = Build(Objects + "ALTER FUNCTION app.f(int) OWNER TO new; ALTER PROCEDURE app.p(int) OWNER TO new; ALTER AGGREGATE app.agg(int) OWNER TO new; ALTER SCHEMA app OWNER TO new;");
        var live = new HashSet<GrantAtom>
        {
            new("function:app.f(int4)", "old", "EXECUTE", false),
            new("procedure:app.p(int4)", "old", "EXECUTE", false),
            new("function:app.agg(int4)", "old", "EXECUTE", false),
            new("schema:app", "old", "USAGE", false),
            new("function:app.f(int4)", "new", "EXECUTE", false),
            new("sequence:app.s", "old", "USAGE", false),
        };

        // Act
        var kept = GrantExpansion.KeptOwnerPrivileges(live, project).Select(static atom => $"{atom.Target} {atom.Grantee}").ToArray();

        // Assert: the old owner loses what it owned; a sequence it owns is not one of a table it loses, so it keeps that.
        CollectionAssert.AreEquivalent(new[] { "function:app.f(int4) new", "sequence:app.s old" }, kept);
    }

    [TestMethod]
    public void ATablesOwnerTakesTheOldOwnersPrivilegesOnItsColumnsAndNoOtherTables()
    {
        // Arrange: t moves from old to new; u stays old's.
        var project = Build(Objects + "ALTER TABLE app.t OWNER TO new; ALTER TABLE app.u OWNER TO old;");
        var live = new HashSet<GrantAtom>
        {
            new("table:app.t", "old", "SELECT", false),
            new("column:app.t.a", "old", "SELECT", false),
            new("column:app.u.a", "old", "SELECT", false),
            new("type:app.ty", "old", "USAGE", false),
            new("sequence:app.s", "old", "USAGE", false),
        };

        // Act
        var kept = GrantExpansion.KeptOwnerPrivileges(live, project).Select(static atom => atom.Target).ToArray();

        // Assert: old loses table t and its column, and with t the sequences it owns (which are not known, so all of them); its type and its table u stay.
        CollectionAssert.AreEquivalent(new[] { "column:app.u.a", "type:app.ty" }, kept);
    }

    [TestMethod]
    public void ASequencesOrTypesOwnerTakesTheOldOwnersPrivilegesOnIt()
    {
        // Arrange
        var project = Build(Objects + "ALTER SEQUENCE app.s OWNER TO new; ALTER TYPE app.ty OWNER TO new;");
        var live = new HashSet<GrantAtom>
        {
            new("sequence:app.s", "old", "USAGE", false),
            new("type:app.ty", "old", "USAGE", false),
            new("type:app.ty", "new", "USAGE", false),
        };

        // Act
        var kept = GrantExpansion.KeptOwnerPrivileges(live, project).Select(static atom => $"{atom.Target} {atom.Grantee}").ToArray();

        // Assert
        CollectionAssert.AreEquivalent(new[] { "type:app.ty new" }, kept);
    }

    [TestMethod]
    public void ARuleOnSchemasToleratesTheSchemaPrivileges()
    {
        // Arrange
        var tolerated = GrantExpansion.DefaultPrivilegeTolerance(Build(Objects + "ALTER DEFAULT PRIVILEGES GRANT ALL ON SCHEMAS TO bob;"));

        // Act / Assert
        Assert.IsTrue(tolerated(new GrantAtom("schema:app", "bob", "CREATE", false)));
        Assert.IsTrue(tolerated(new GrantAtom("schema:app", "bob", "USAGE", false)));
    }

    private static IEnumerable<string> Atoms(DatabaseModel model)
        => model.Grants.Values
            .SelectMany(grant => GrantExpansion.Expand(grant, model))
            .Select(static atom => $"{atom.Target} {atom.Grantee} {atom.Privilege}")
            .Order(StringComparer.Ordinal);

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

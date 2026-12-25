// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-146: <see cref="OwnerCoverage.CountWithoutOwner"/> counts every kind of object that has an owner to set, each under the kind its owner is stated
/// as, and the schema each one is in. For each kind: the object stated and its schema not counts the schema; the object not stated and its schema stated
/// counts the object.
/// </summary>
[TestClass]
public sealed class OwnerCoverageKindTests
{
    /// <summary>Objects every case uses (a table to collect statistics on, an event trigger's function), all with their owners stated.</summary>
    private const string Base = """
        CREATE SCHEMA base; ALTER SCHEMA base OWNER TO o;
        CREATE TABLE base.t (a int, b int); ALTER TABLE base.t OWNER TO o;
        CREATE FUNCTION base.evt() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN NULL; END $$; ALTER FUNCTION base.evt() OWNER TO o;
        CREATE FOREIGN DATA WRAPPER basew; ALTER FOREIGN DATA WRAPPER basew OWNER TO o;

        """;

    [TestMethod]
    [DataRow("CREATE TABLE s.x (i int);", "ALTER TABLE s.x OWNER TO o;")]
    [DataRow("CREATE VIEW s.x AS SELECT 1 AS i;", "ALTER VIEW s.x OWNER TO o;")]
    [DataRow("CREATE MATERIALIZED VIEW s.x AS SELECT 1 AS i;", "ALTER MATERIALIZED VIEW s.x OWNER TO o;")]
    [DataRow("CREATE SEQUENCE s.x;", "ALTER SEQUENCE s.x OWNER TO o;")]
    [DataRow("CREATE FUNCTION s.x() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;", "ALTER FUNCTION s.x() OWNER TO o;")]
    [DataRow("CREATE PROCEDURE s.x() LANGUAGE sql AS $$ SELECT 1 $$;", "ALTER PROCEDURE s.x() OWNER TO o;")]
    [DataRow("CREATE AGGREGATE s.x(integer) (SFUNC = int4pl, STYPE = integer);", "ALTER AGGREGATE s.x(integer) OWNER TO o;")]
    [DataRow("CREATE OPERATOR s.#+# (LEFTARG = integer, RIGHTARG = integer, FUNCTION = int4pl);", "ALTER OPERATOR s.#+# (integer, integer) OWNER TO o;")]
    [DataRow("CREATE TYPE s.x AS ENUM ('a');", "ALTER TYPE s.x OWNER TO o;")]
    [DataRow("CREATE DOMAIN s.x AS integer;", "ALTER DOMAIN s.x OWNER TO o;")]
    [DataRow("CREATE COLLATION s.x (provider = icu, locale = 'und');", "ALTER COLLATION s.x OWNER TO o;")]
    [DataRow("CREATE STATISTICS s.x ON a, b FROM base.t;", "ALTER STATISTICS s.x OWNER TO o;")]
    [DataRow("CREATE TEXT SEARCH DICTIONARY s.x (TEMPLATE = simple);", "ALTER TEXT SEARCH DICTIONARY s.x OWNER TO o;")]
    [DataRow("CREATE TEXT SEARCH CONFIGURATION s.x (PARSER = pg_catalog.\"default\");", "ALTER TEXT SEARCH CONFIGURATION s.x OWNER TO o;")]
    public void AnObjectOfASchemaIsCountedUnderItsOwnKindAndSoIsItsSchema(string create, string owner)
    {
        // Act: the object's owner stated, its schema's not; then its schema's stated, the object's not.
        var schemaLeftOut = Build(Base + "CREATE SCHEMA s; " + create + " " + owner);
        var objectLeftOut = Build(Base + "CREATE SCHEMA s; ALTER SCHEMA s OWNER TO o; " + create);
        var neither = Build(Base + "CREATE SCHEMA s; ALTER SCHEMA s OWNER TO o; " + create + " " + owner);

        // Assert
        Assert.AreEqual(1, OwnerCoverage.CountWithoutOwner(schemaLeftOut), "the schema s");
        Assert.AreEqual(1, OwnerCoverage.CountWithoutOwner(objectLeftOut), "the object");
        Assert.AreEqual(0, OwnerCoverage.CountWithoutOwner(neither), string.Join(", ", neither.Owners.Keys));
        Assert.AreEqual(0, neither.Diagnostics.Count(static d => d.Severity != SemanticDiagnosticSeverity.Info), string.Join("; ", neither.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    [DataRow("CREATE EVENT TRIGGER x ON ddl_command_end EXECUTE FUNCTION base.evt();", "ALTER EVENT TRIGGER x OWNER TO o;")]
    [DataRow("CREATE PUBLICATION x FOR TABLE base.t;", "ALTER PUBLICATION x OWNER TO o;")]
    [DataRow("CREATE FOREIGN DATA WRAPPER x;", "ALTER FOREIGN DATA WRAPPER x OWNER TO o;")]
    [DataRow("CREATE SERVER x FOREIGN DATA WRAPPER basew;", "ALTER SERVER x OWNER TO o;")]
    public void AnObjectOfNoSchemaIsCountedUnderItsOwnKind(string create, string owner)
    {
        // Act
        var leftOut = Build(Base + create);
        var stated = Build(Base + create + " " + owner);

        // Assert
        Assert.AreEqual(1, OwnerCoverage.CountWithoutOwner(leftOut));
        Assert.AreEqual(0, OwnerCoverage.CountWithoutOwner(stated), string.Join(", ", stated.Owners.Keys));
    }

    [TestMethod]
    public void ASequenceASerialColumnOwnsHasNoOwnerToStateAndIsNotCounted()
    {
        // Act: a serial column's sequence follows its table, as an identity column's does, though it is not an identity sequence.
        var model = Build("CREATE SCHEMA s; ALTER SCHEMA s OWNER TO o; CREATE TABLE s.t (id serial); ALTER TABLE s.t OWNER TO o;");

        // Assert
        Assert.AreEqual(1, model.Sequences.Count);
        Assert.IsFalse(model.Sequences.Values.Single().IsIdentityOwned);
        Assert.AreEqual(0, OwnerCoverage.CountWithoutOwner(model), string.Join(", ", model.Sequences.Keys));
    }

    [TestMethod]
    public void ASequenceOwnedByAColumnIsNotCounted()
    {
        // Act
        var model = Build("CREATE SCHEMA s; ALTER SCHEMA s OWNER TO o; CREATE TABLE s.t (id int); ALTER TABLE s.t OWNER TO o; CREATE SEQUENCE s.q OWNED BY s.t.id;");

        // Assert
        Assert.AreEqual(0, OwnerCoverage.CountWithoutOwner(model));
    }

    [TestMethod]
    public void ANullModelIsRefused()
    {
        // Act / Assert
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => OwnerCoverage.Describe(null!)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => OwnerCoverage.CountWithoutOwner(null!)).ParamName);
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

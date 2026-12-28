// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-290: every place the tenant template can name another schema is checked (a table's parent, type, and copy source, a column's type, default, and
/// generated expression, a routine's body and signature, a domain's, type's, trigger's, policy's, aggregate's, operator's, and statistics object's
/// references), and the words of each error and of the warning about routines that do not set their search path.
/// </summary>
[TestClass]
public sealed class TenantTemplateReferenceTests
{
    private const string Prefix = "tenant";

    private const string Shared = """
        CREATE SCHEMA platform;
        CREATE TABLE platform.currencies (code char(3) PRIMARY KEY);
        """;

    private const string OneTenantsRest = " refers to an object in 'tenant_acme', which is one tenant's schema. The template is the same for every tenant, so it cannot refer to one tenant's objects.";

    [TestMethod]
    [DataRow("CREATE TABLE p (id int) PARTITION BY RANGE (id); CREATE TABLE c PARTITION OF tenant_acme.p FOR VALUES FROM (1) TO (2);", "Table tenant.c")]
    [DataRow("CREATE TYPE ty AS (a int); CREATE TABLE c OF tenant_acme.ty;", "Table tenant.c")]
    [DataRow("CREATE TABLE p (id int); CREATE TABLE c () INHERITS (tenant_acme.p);", "Table tenant.c")]
    [DataRow("CREATE TABLE p (id int); CREATE TABLE c (LIKE tenant_acme.p);", "Table tenant.c")]
    [DataRow("CREATE TABLE a (n int); ALTER TABLE a ADD COLUMN x tenant_acme.ty;", "AlterTableAddColumn tenant.a")]
    [DataRow("CREATE TABLE p (id int) PARTITION BY RANGE (id); CREATE TABLE c (id int); ALTER TABLE p ATTACH PARTITION tenant_acme.c FOR VALUES FROM (1) TO (2);", "AlterTableAttachPartition tenant.p")]
    [DataRow("CREATE TABLE a (n int); ALTER TABLE a ADD CONSTRAINT k CHECK (tenant_acme.f(n) > 0);", "Constraint tenant.k")]
    [DataRow("CREATE TABLE a (n int); CREATE INDEX i ON a (tenant_acme.f(n));", "Index tenant.i")]
    [DataRow("CREATE TABLE a (n int); CREATE INDEX i ON a (n) WHERE tenant_acme.f(n) > 0;", "Index tenant.i")]
    [DataRow("CREATE TABLE a (n int); CREATE VIEW v AS SELECT * FROM tenant_acme.a;", "View tenant.v")]
    [DataRow("CREATE VIEW v AS SELECT tenant_acme.f(1) AS x;", "View tenant.v")]
    [DataRow("CREATE FUNCTION f() RETURNS int LANGUAGE sql SET search_path FROM CURRENT RETURN tenant_acme.g();", "Function tenant.f")]
    [DataRow("CREATE FUNCTION f(a tenant_acme.ty) RETURNS int LANGUAGE sql SET search_path FROM CURRENT RETURN 1;", "Function tenant.f")]
    [DataRow("CREATE FUNCTION f(a tenant_acme.ty[]) RETURNS int LANGUAGE sql SET search_path FROM CURRENT RETURN 1;", "Function tenant.f")]
    [DataRow("CREATE FUNCTION f() RETURNS tenant_acme.ty LANGUAGE sql SET search_path FROM CURRENT RETURN NULL;", "Function tenant.f")]
    [DataRow("CREATE PROCEDURE p() LANGUAGE sql SET search_path FROM CURRENT BEGIN ATOMIC SELECT tenant_acme.g(); END;", "Procedure tenant.p")]
    [DataRow("CREATE PROCEDURE p(a tenant_acme.ty) LANGUAGE sql SET search_path FROM CURRENT BEGIN ATOMIC SELECT 1; END;", "Procedure tenant.p")]
    [DataRow("CREATE DOMAIN d AS tenant_acme.ty;", "Domain tenant.d")]
    [DataRow("CREATE DOMAIN d AS int CHECK (tenant_acme.f(VALUE) > 0);", "Domain tenant.d")]
    [DataRow("CREATE TYPE ty AS (a tenant_acme.other);", "Type tenant.ty")]
    [DataRow("CREATE TYPE r AS RANGE (SUBTYPE = tenant_acme.other);", "Type tenant.r")]
    [DataRow("CREATE TABLE a (n int); CREATE TRIGGER tr BEFORE INSERT ON a FOR EACH ROW EXECUTE FUNCTION tenant_acme.trf();", "Trigger tenant.tr")]
    [DataRow("CREATE TABLE a (n int); CREATE TRIGGER tr BEFORE INSERT ON a FOR EACH ROW WHEN (tenant_acme.f(NEW.n) > 0) EXECUTE FUNCTION trf();", "Trigger tenant.tr")]
    [DataRow("CREATE TABLE a (n int); CREATE POLICY po ON a USING (tenant_acme.f(n) > 0);", "Policy tenant.po")]
    [DataRow("CREATE TABLE a (n int); CREATE POLICY po ON a WITH CHECK (tenant_acme.f(n) > 0);", "Policy tenant.po")]
    [DataRow("CREATE AGGREGATE agg(tenant_acme.ty) (SFUNC = sf, STYPE = int);", "Aggregate tenant.agg")]
    [DataRow("CREATE AGGREGATE agg(VARIADIC tenant_acme.ty[]) (SFUNC = sf, STYPE = int);", "Aggregate tenant.agg")]
    [DataRow("CREATE AGGREGATE agg(int) (SFUNC = tenant_acme.sf, STYPE = int);", "Aggregate tenant.agg")]
    [DataRow("CREATE OPERATOR === (LEFTARG = tenant_acme.ty, RIGHTARG = int, FUNCTION = eq);", "Operator tenant.===")]
    [DataRow("CREATE OPERATOR === (LEFTARG = int, RIGHTARG = tenant_acme.ty, FUNCTION = eq);", "Operator tenant.===")]
    [DataRow("CREATE OPERATOR === (LEFTARG = int, RIGHTARG = int, FUNCTION = tenant_acme.eq);", "Operator tenant.===")]
    [DataRow("CREATE OPERATOR === (LEFTARG = int, RIGHTARG = int, FUNCTION = eq, RESTRICT = tenant_acme.sel);", "Operator tenant.===")]
    [DataRow("CREATE OPERATOR === (LEFTARG = int, RIGHTARG = int, FUNCTION = eq, JOIN = tenant_acme.joinsel);", "Operator tenant.===")]
    [DataRow("CREATE TABLE t (a int, b int); CREATE STATISTICS st ON a, b FROM tenant_acme.t;", "Statistics tenant.st")]
    [DataRow("CREATE TABLE a (n int DEFAULT tenant_acme.f());", "Table tenant.a")]
    [DataRow("CREATE TABLE a (n int GENERATED ALWAYS AS (tenant_acme.f()) STORED);", "Table tenant.a")]
    [DataRow("CREATE TABLE a (n int CHECK ((n)::tenant_acme.ty IS NOT NULL));", "Constraint")]
    [DataRow("CREATE TABLE a (n int CHECK (n OPERATOR(tenant_acme.===) 1));", "Constraint")]
    public void AReferenceToOneTenantsSchemaAnywhereInTheTemplateIsAnError(string template, string what)
    {
        // Act
        var errors = Errors(Shared, template);

        // Assert
        Assert.AreEqual(1, errors.Count, string.Join(" | ", errors));
        Assert.AreEqual("Tenant template: " + what + OneTenantsRest, errors[0]);
    }

    [TestMethod]
    [DataRow("CREATE TABLE p (id int) PARTITION BY RANGE (id); CREATE TABLE c PARTITION OF p FOR VALUES FROM (1) TO (2);")]
    [DataRow("CREATE TYPE ty AS (a int); CREATE TABLE c OF ty;")]
    [DataRow("CREATE TABLE p (id int); CREATE TABLE c () INHERITS (p);")]
    [DataRow("CREATE TABLE p (id int); CREATE TABLE c (LIKE p);")]
    [DataRow("CREATE TABLE p (id int) PARTITION BY RANGE (id); CREATE TABLE c (id int); ALTER TABLE p ATTACH PARTITION c FOR VALUES FROM (1) TO (2);")]
    [DataRow("CREATE TABLE t (a int, b int); CREATE STATISTICS st ON a, b FROM t;")]
    public void TheSameReferenceWrittenWithoutASchemaIsAccepted(string template)
    {
        // Act / Assert
        var errors = Errors(Shared, template);
        Assert.IsEmpty(errors, string.Join(" | ", errors));
    }

    [TestMethod]
    [DataRow("ALTER SCHEMA other OWNER TO r;", "The owner of schema other")]
    [DataRow("ALTER DEFAULT PRIVILEGES IN SCHEMA other GRANT SELECT ON TABLES TO PUBLIC;", "ALTER DEFAULT PRIVILEGES IN SCHEMA other")]
    public void AStatementAboutAnotherSchemaIsAnErrorThatSaysWhereItGoes(string template, string what)
    {
        // Act
        var errors = Errors(Shared, template);

        // Assert
        Assert.AreEqual(
            $"Tenant template: {what}: the tenant template can name only its own schema, written as tenant (the stand-in for each tenant's schema), not 'other'. Put a statement about another schema in the shared project.",
            errors.Single());
    }

    [TestMethod]
    public void DefaultPrivilegesWithoutInSchemaInTheTemplateSayHowToWriteThem()
    {
        // Act / Assert
        Assert.AreEqual(
            "Tenant template: ALTER DEFAULT PRIVILEGES without IN SCHEMA applies to every schema, so it cannot be in the tenant template. Write IN SCHEMA tenant to set them in each tenant's schema, or put it in the shared project.",
            Errors(Shared, "ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO PUBLIC;").Single());
    }

    [TestMethod]
    public void AnObjectWrittenWithTheStandInIsAnErrorThatSaysWhy()
    {
        // Act / Assert
        Assert.AreEqual(
            "Tenant template: Table tenant.extra is written with the schema 'tenant'. The tenant template writes its own objects without a schema: it is read once for each tenant, "
            + "with that tenant's schema as the default, and deployed as written, so a schema written here would not follow the tenant.",
            Errors(Shared, "CREATE TABLE tenant.extra (id int);").Single());
    }

    [TestMethod]
    public void AReferenceWrittenWithTheStandInIsAnErrorThatSaysWhy()
    {
        // Act / Assert
        Assert.AreEqual(
            "Tenant template: View tenant.v refers to an object written with the schema 'tenant', the stand-in. Refer to the tenant's own objects without a schema: the template is read once "
            + "for each tenant, with that tenant's schema first on the search path, and deployed as written, so a schema written here would not follow the tenant.",
            Errors(Shared, "CREATE TABLE a (id int); CREATE VIEW v AS SELECT * FROM tenant.a;").Single());
    }

    [TestMethod]
    public void AnUnnamedObjectInASharedSchemaIsAnErrorThatSaysWhereItGoes()
    {
        // Act / Assert
        Assert.AreEqual(
            "Tenant template: Index is in the shared schema 'platform'. The tenant template can create and change only the tenant's own objects, since it is applied once "
            + "per tenant; put objects of a shared schema in the shared project. (The template may refer to a shared object, as in REFERENCES platform.name.)",
            Errors(Shared, "CREATE INDEX ON platform.currencies (code);").Single());
    }

    [TestMethod]
    [DataRow("CREATE FUNCTION evt() RETURNS event_trigger LANGUAGE plpgsql SET search_path FROM CURRENT AS $$ BEGIN NULL; END $$; CREATE EVENT TRIGGER et ON ddl_command_start EXECUTE FUNCTION evt();", "The event trigger et")]
    [DataRow("CREATE CAST (int AS text) WITH INOUT;", "The cast ")]
    public void AnObjectOfTheWholeDatabaseInTheTemplateIsAnError(string template, string what)
    {
        // Act
        var error = Errors(Shared, template).Single();

        // Assert
        StringAssert.StartsWith(error, "Tenant template: " + what);
        StringAssert.EndsWith(error, " belongs to the whole database, not to a schema, so it cannot be in the tenant template, which is applied once per tenant. Put it in the shared project.");
    }

    [TestMethod]
    public void ASharedObjectInATenantsSchemaIsAnErrorWithoutTheTemplatesPrefix()
    {
        // Act / Assert
        Assert.AreEqual(
            "Table tenant_acme.extra is in the schema 'tenant_acme', which is a tenant's schema. The shared project cannot declare or refer to a tenant's objects: they are the template's, and differ by tenant.",
            Errors(Shared + "CREATE TABLE tenant_acme.extra (id int);", string.Empty).Single());
    }

    [TestMethod]
    [DataRow(1, "(function f1)")]
    [DataRow(3, "(function f1, function f2, function f3)")]
    [DataRow(4, "(function f1, function f2, function f3, and 1 more)")]
    public void TheWarningAboutRoutinesWithoutASearchPathNamesTheFirstThree(int count, string named)
    {
        // Arrange
        var template = string.Concat(Enumerable.Range(1, count).Select(static i => $"CREATE FUNCTION f{i}() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;\n"));
        var trees = Parse(template, Prefix).Select(static tree => tree with { FilePath = "tenant.sql" }).ToArray();

        // Act
        var warning = TenantTemplateCheck.Check(Parse(Shared), trees, Prefix).Single();

        // Assert
        Assert.AreEqual(
            $"Tenant template: {count} routine(s) {named} do not set search_path. PostgreSQL resolves the names in such a body when it runs, along "
            + "the caller's search_path, which may not start with the tenant's schema. Add SET search_path FROM CURRENT to each: hkmast creates a tenant's "
            + "routines with that tenant's schema first on the path, so FROM CURRENT keeps it. Or make sure every session sets search_path to the tenant's schema.",
            warning.Message);
        Assert.AreEqual("tenant.sql", warning.Location?.FilePath);
        Assert.AreEqual(1, warning.Location?.Line);
    }

    [TestMethod]
    public void ARoutineWithNoSignatureOrASchemaStatementWithNoNameIsPassedOver()
    {
        // Arrange: nodes as a model built by hand may have them.
        var function = new PgQueryParser(Prefix).Parse("CREATE FUNCTION f() RETURNS int LANGUAGE sql SET search_path FROM CURRENT RETURN 1;").Nodes.OfType<FunctionNode>().Single() with { Signature = null };
        var tree = new SqlSyntaxTree(string.Empty, null, [], [function, new OwnerNode("Schema", null, null, "r")], []);

        // Act
        var diagnostics = TenantTemplateCheck.Check([], [tree], Prefix);

        // Assert
        Assert.IsEmpty(diagnostics, string.Join(" | ", diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void NoTreesOrABlankPrefixIsRefused()
    {
        // Act / Assert
        Assert.AreEqual("sharedTrees", Assert.ThrowsExactly<ArgumentNullException>(() => TenantTemplateCheck.Check(null!, [], Prefix)).ParamName);
        Assert.AreEqual("templateTrees", Assert.ThrowsExactly<ArgumentNullException>(() => TenantTemplateCheck.Check([], null!, Prefix)).ParamName);
        Assert.AreEqual("prefix", Assert.ThrowsExactly<ArgumentException>(() => TenantTemplateCheck.Check([], [], " ")).ParamName);
    }

    private static List<string> Errors(string shared, string template)
        => TenantTemplateCheck.Check(Parse(shared), Parse(template, Prefix), Prefix)
            .Where(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error)
            .Select(static diagnostic => diagnostic.Message)
            .ToList();

    private static IReadOnlyList<SqlSyntaxTree> Parse(string sql, string? schema = null)
        => schema is null
            ? [new PgQueryParser().Parse(sql)]
            : [new PgQueryParser(schema).Parse(sql) with { SearchPath = [schema, "platform", "public"] }];
}

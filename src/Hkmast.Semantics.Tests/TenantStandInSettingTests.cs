// G-460 (package P6)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-290b: what <see cref="TenantStandIn.Replace"/> takes and what it keeps: a routine's <c>search_path</c> setting as written is given the tenant's schema,
/// its other settings are left as they are, and the stand-in schema's own node keeps what the parser said about it.
/// </summary>
[TestClass]
public sealed class TenantStandInSettingTests
{
    [TestMethod]
    public void ASearchPathWrittenWithoutQuotesKeepsItsSpellingWithTheTenantsSchema()
    {
        // Act
        var setting = Settings("CREATE FUNCTION f() RETURNS bigint LANGUAGE sql SET search_path = tenant, platform AS $$ SELECT 1 $$;").Single();

        // Assert: what publish writes is the clause as written, with the tenant's schema for the stand-in.
        CollectionAssert.AreEqual(new[] { "tenant_acme", "platform" }, setting.Values.ToArray());
        Assert.AreEqual("SET search_path = tenant_acme, platform", setting.Render());
    }

    [TestMethod]
    public void AnotherSettingBesideTheSearchPathIsLeftAsWritten()
    {
        // Act
        var settings = Settings("CREATE FUNCTION f() RETURNS bigint LANGUAGE sql SET application_name = 'tenant' SET search_path = tenant AS $$ SELECT 1 $$;");

        // Assert
        var other = settings.Single(static setting => setting.Name == "application_name");
        CollectionAssert.AreEqual(new[] { "tenant" }, other.Values.ToArray());
        Assert.AreEqual("SET application_name = 'tenant'", other.Render());
        CollectionAssert.AreEqual(new[] { "tenant_acme" }, settings.Single(static setting => setting.Name == "search_path").Values.ToArray());
    }

    [TestMethod]
    public void ASearchPathAmongOtherSettingsOfAProcedureIsTheTenants()
    {
        // Act
        var tree = new PgQueryParser("tenant_acme").Parse("CREATE PROCEDURE p() LANGUAGE sql SET work_mem = '64MB' SET search_path = tenant AS $$ SELECT 1 $$;");
        var procedure = TenantStandIn.Replace([tree], "tenant", "tenant_acme").Single().Nodes.OfType<ProcedureNode>().Single();

        // Assert
        CollectionAssert.AreEqual(new[] { "tenant_acme" }, procedure.Signature!.Settings.Single(static setting => setting.Name == "search_path").Values.ToArray());
    }

    [TestMethod]
    public void ASearchPathWithNoWrittenTextIsGivenTheTenantsSchemaInItsValues()
    {
        // Arrange: a setting read without its text (as a model built by hand may have it).
        var tree = new PgQueryParser("tenant_acme").Parse("CREATE FUNCTION f() RETURNS bigint LANGUAGE sql SET search_path = tenant AS $$ SELECT 1 $$;");
        var function = tree.Nodes.OfType<FunctionNode>().Single();
        var signature = function.Signature! with { Settings = [function.Signature!.Settings.Single() with { WrittenText = null }] };
        tree = tree with { Nodes = [function with { Signature = signature }] };

        // Act
        var setting = TenantStandIn.Replace([tree], "tenant", "tenant_acme").Single().Nodes.OfType<FunctionNode>().Single().Signature!.Settings.Single();

        // Assert
        Assert.IsNull(setting.WrittenText);
        CollectionAssert.AreEqual(new[] { "tenant_acme" }, setting.Values.ToArray());
    }

    [TestMethod]
    public void TheStandInSchemasNodeKeepsWhetherItsSchemaWasDefaulted()
    {
        // Arrange
        var tree = new SqlSyntaxTree(string.Empty, null, [], [new SchemaNode("tenant") { IsSchemaDefaulted = true }], []);

        // Act
        var schema = TenantStandIn.Replace([tree], "tenant", "tenant_acme").Single().Nodes.OfType<SchemaNode>().Single();

        // Assert
        Assert.AreEqual("tenant_acme", schema.Name);
        Assert.IsTrue(schema.IsSchemaDefaulted);
    }

    [TestMethod]
    public void NoTreesOrABlankSchemaIsRefused()
    {
        // Act / Assert
        Assert.AreEqual("trees", Assert.ThrowsExactly<ArgumentNullException>(() => TenantStandIn.Replace(null!, "tenant", "tenant_acme")).ParamName);
        Assert.AreEqual("standIn", Assert.ThrowsExactly<ArgumentException>(() => TenantStandIn.Replace([], " ", "tenant_acme")).ParamName);
        Assert.AreEqual("schema", Assert.ThrowsExactly<ArgumentException>(() => TenantStandIn.Replace([], "tenant", " ")).ParamName);
    }

    private static IReadOnlyList<RoutineSetting> Settings(string template)
        => TenantStandIn.Replace([new PgQueryParser("tenant_acme").Parse(template)], "tenant", "tenant_acme").Single().Nodes.OfType<FunctionNode>().Single().Signature!.Settings;
}

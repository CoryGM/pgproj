using PgProj.Core;

namespace PgProj.Engine.Tests;

/// <summary>
/// G-381: a syntax error in a tenant's deploy script was reported at a column off by the difference in length between <c>:'tenant_schema'</c> (or
/// <c>:"tenant_schema"</c>) and the stand-in schema's name put in its place, since the text checked was not the file's. <c>build</c> and the check of one
/// document now give the file's own position.
/// </summary>
[TestClass]
public sealed class TenantScriptPositionTests
{
    private const string Root = "/g381";

    private static string ProjectFile => Path.GetFullPath(Path.Combine(Root, "pgproj.json"));

    private static string Script => Path.GetFullPath(Path.Combine(Root, "scripts", "tenant.sql"));

    [TestMethod]
    [DataRow("SELECT :'tenant_schema' FROM FROM;\n", 1, 30)]
    [DataRow("INSERT INTO :\"tenant_schema\".t VALUES (1,, 2);\n", 1, 42)]
    [DataRow("SELECT :'tenant_id', :'tenant_schema';\nSELECT :\"tenant_schema\".f(1,, 2);\n", 2, 29)]
    public async Task BuildReportsTheErrorAtItsPlaceInTheFile(string script, int line, int column)
    {
        var result = await new PgProjEngine().BuildAsync(new BuildRequest { Files = Project(script), ProjectFilePath = ProjectFile }, TestContext.CancellationToken);

        var error = result.Diagnostics.Single(static diagnostic => diagnostic.Severity == EngineSeverity.Error);
        Assert.AreEqual(Script, error.File);
        Assert.AreEqual(line, error.Line, error.Message);
        Assert.AreEqual(column, error.Column, error.Message);
    }

    [TestMethod]
    public async Task CheckingTheScriptAloneReportsTheSamePlace()
    {
        var check = await new PgProjEngine().CheckDocumentAsync(
            new DocumentCheckRequest { Files = Project("SELECT :'tenant_schema' FROM FROM;\n"), ProjectFilePath = ProjectFile, DocumentPath = Script },
            TestContext.CancellationToken);

        var error = check.Diagnostics.Single(static diagnostic => diagnostic.Severity == EngineSeverity.Error);
        Assert.AreEqual(1, error.Line);
        Assert.AreEqual(30, error.Column);
    }

    [TestMethod]
    public async Task ACommitAfterAVariableIsReportedAtItsPlaceToo()
    {
        var result = await new PgProjEngine().BuildAsync(
            new BuildRequest { Files = Project("SELECT :'tenant_schema'; COMMIT;\n"), ProjectFilePath = ProjectFile },
            TestContext.CancellationToken);

        var error = result.Diagnostics.Single(static diagnostic => diagnostic.Severity == EngineSeverity.Error);
        Assert.AreEqual(1, error.Line, error.Message);
        Assert.AreEqual(26, error.Column, error.Message);
    }

    private static InMemoryFileSource Project(string script)
    {
        var files = new InMemoryFileSource();
        void Put(string path, string text) => files.Set(Path.GetFullPath(Path.Combine(Root, path)), text);
        Put("pgproj.json", """
            { "name": "g381", "version": "1", "source": "./sql", "tenants": { "template": "./sql/Tenant", "prefix": "t", "predeploy": "./scripts/tenant.sql" } }
            """);
        Put("sql/Schema/app.sql", "CREATE SCHEMA app;\n");
        Put("sql/Tenant/orders.sql", "CREATE TABLE orders (id bigint PRIMARY KEY);\n");
        Put("scripts/tenant.sql", script);
        return files;
    }

    public TestContext TestContext { get; set; } = null!;
}

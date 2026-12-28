using Hkmast.Core;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Engine.Tests;

/// <summary>
/// G-290e: which files of a deploy script run for a part of a publish, and a tenant's values for psql's variables. A project's file marked <c>when=changed</c>
/// runs when there are changes; a tenant's <c>tenant-changed</c> file when the tenant has changes, <c>tenant-created</c> when hkmast creates its schema or
/// it has no objects yet; an unmarked file always. A tenant's script starts by creating a new tenant's schema and setting the tenant's values.
/// </summary>
[TestClass]
public sealed class DeployScriptsTests
{
    private static readonly ChangeSet NoChanges = new() { Added = [], Removed = [], Modified = [] };

    [TestMethod]
    public void AProjectsChangedFileRunsOnlyWithChanges()
    {
        using var directory = new TempDirectory();
        var project = directory.Project(post: "-- hkmast: run when=changed\nINSERT INTO log VALUES (1);\n");

        Assert.IsNull(DeployScripts.ForProject(project, NoChanges).Post, "nothing runs, so there is no script");
        StringAssert.Contains(DeployScripts.ForProject(project, OneChange()).Post!, "INSERT INTO log VALUES (1);");
    }

    [TestMethod]
    public void ATenantsFilesRunByTheirMarkers()
    {
        using var directory = new TempDirectory();
        directory.Write("seed.sql", "-- hkmast: run when=tenant-created\nINSERT INTO :\"tenant_schema\".customers (name) VALUES ('walk-in');\n");
        directory.Write("audit.sql", "-- hkmast: run when=tenant-changed\nINSERT INTO platform.audit VALUES (:'tenant_id');\n");
        directory.Write("always.sql", "UPDATE :\"tenant_schema\".settings SET touched = now();\n");
        var tenants = directory.Tenants(post: ":r seed.sql\n:r audit.sql\n:r always.sql\n");

        var upToDate = DeployScripts.ForTenant(tenants, new TenantTarget("acme", "tenant_acme", Exists: true), NoChanges, LiveWithTable("tenant_acme"));
        var changed = DeployScripts.ForTenant(tenants, new TenantTarget("acme", "tenant_acme", Exists: true), OneChange(), LiveWithTable("tenant_acme"));
        var created = DeployScripts.ForTenant(tenants, new TenantTarget("newco", "tenant_newco", Exists: false), OneChange(), DatabaseModel.Empty);

        StringAssert.Contains(upToDate.Post!, "-- hkmast: skipped seed.sql (it runs when=tenant-created)");
        StringAssert.Contains(upToDate.Post!, "-- hkmast: skipped audit.sql (it runs when=tenant-changed)");
        StringAssert.Contains(upToDate.Post!, "UPDATE \"tenant_acme\".settings SET touched = now();");
        StringAssert.Contains(changed.Post!, "INSERT INTO platform.audit VALUES ('acme');");
        StringAssert.Contains(changed.Post!, "-- hkmast: skipped seed.sql");
        StringAssert.Contains(created.Post!, "INSERT INTO \"tenant_newco\".customers (name) VALUES ('walk-in');");
        StringAssert.Contains(created.Post!, "INSERT INTO platform.audit VALUES ('newco');");
    }

    [TestMethod]
    public void AnExistingSchemaWithNoObjectsIsCreatedForTheMarker()
    {
        using var directory = new TempDirectory();
        directory.Write("seed.sql", "-- hkmast: run when=tenant-created\nSELECT 1;\n");
        var tenants = directory.Tenants(post: ":r seed.sql\n");

        var firstFill = DeployScripts.ForTenant(tenants, new TenantTarget("acme", "tenant_acme", Exists: true), OneChange(), DatabaseModel.Empty);
        var filled = DeployScripts.ForTenant(tenants, new TenantTarget("acme", "tenant_acme", Exists: true), OneChange(), LiveWithTable("tenant_acme"));

        StringAssert.Contains(firstFill.Post!, "SELECT 1;");
        Assert.IsNull(filled.Post, "nothing runs once the schema has objects");
    }

    [TestMethod]
    public void ATenantsScriptStartsWithItsSchemaAndSettings()
    {
        using var directory = new TempDirectory();
        var tenants = directory.Tenants(pre: "SELECT 1;\n");

        var newTenant = DeployScripts.ForTenant(tenants, new TenantTarget("O'Neil", "tenant_O'Neil", Exists: false), NoChanges, DatabaseModel.Empty);
        var existing = DeployScripts.ForTenant(tenants, new TenantTarget("acme", "tenant_acme", Exists: true), NoChanges, LiveWithTable("tenant_acme"));

        StringAssert.StartsWith(newTenant.Pre!, "CREATE SCHEMA IF NOT EXISTS \"tenant_O'Neil\";" + Environment.NewLine + "SET LOCAL hkmast.tenant_schema = 'tenant_O''Neil';" + Environment.NewLine + "SET LOCAL hkmast.tenant_id = 'O''Neil';");
        StringAssert.StartsWith(existing.Pre!, "SET LOCAL hkmast.tenant_schema = 'tenant_acme';");
        StringAssert.Contains(newTenant.Pre!, "SET LOCAL pgproj.tenant_schema = 'tenant_O''Neil';", "the names before 0.6.0, until 1.0");
        StringAssert.Contains(newTenant.Pre!, "SET LOCAL pgproj.tenant_id = 'O''Neil';");
    }

    [TestMethod]
    public void ATenantWithNothingToRunHasNoScript()
    {
        using var directory = new TempDirectory();
        directory.Write("seed.sql", "-- hkmast: run when=tenant-created\nSELECT 1;\n");
        var tenants = directory.Tenants(post: ":r seed.sql\n");

        Assert.AreEqual((null, null), DeployScripts.ForTenant(tenants, new TenantTarget("acme", "tenant_acme", Exists: true), NoChanges, LiveWithTable("tenant_acme")));
    }

    /// <summary>
    /// G-336 (the user's design of 2026-11-09) replaces G-290e's rule that only a tenant's scripts may use variables: the project's own may use any but a
    /// tenant's, and a tenant's may use any, the others being the environment's; neither needs a value to build.
    /// </summary>
    [TestMethod]
    public void BuildChecksTheVariablesOfEachScript()
    {
        using var directory = new TempDirectory();
        var project = directory.Project(post: "INSERT INTO log VALUES (:'tenant_id');\n") with { Tenants = directory.Tenants(pre: "SELECT :'tenant_name', :'tenant_id';\n") };

        var errors = DeployScripts.Check(project, new PgQueryParser()).Select(static diagnostic => diagnostic.Message).ToArray();

        Assert.HasCount(1, errors, string.Join(" | ", errors));
        StringAssert.StartsWith(errors[0], "The project's deploy script uses :'tenant_id': tenant_schema and tenant_id are only for a tenant's scripts");
    }

    [TestMethod]
    public void TheProjectsScriptsMayUseTheEnvironmentsVariablesAndBuildWithoutTheirValues()
    {
        using var directory = new TempDirectory();
        var project = directory.Project(
            post: "ALTER ROLE app PASSWORD :'app_password';\nGRANT SELECT ON ALL TABLES IN SCHEMA public TO :\"reporting_role\";\n") with { Tenants = directory.Tenants(pre: "SELECT set_config('app.region', :'region', true);\n") };

        var problems = DeployScripts.Check(project, new PgQueryParser()).ToArray();
        var syntax = DeployScriptCheck.CheckSyntax(project, file => new PgQueryParser().Parse(ScriptVariables.StandIn(file.Text))).ToArray();

        Assert.IsEmpty(problems, string.Join(" | ", problems.Select(static problem => problem.Message)));
        Assert.IsEmpty(syntax, string.Join(" | ", syntax.Select(static problem => problem.Message)));
    }

    /// <summary>G-335 (the user's decisions of 2026-11-09): build reports a deploy script's transaction control, the project's and a tenant's, at its line.</summary>
    [TestMethod]
    public void BuildReportsTransactionControlInTheProjectsAndATenantsScripts()
    {
        using var directory = new TempDirectory();
        var project = directory.Project(post: "ALTER ROLE app PASSWORD :'app_password';\nCOMMIT;\nBEGIN;\n") with { Tenants = directory.Tenants(pre: "SELECT 1;\nVACUUM :\"tenant_schema\".orders;\n") };

        var problems = DeployScripts.Check(project, new PgQueryParser()).ToArray();

        var commit = problems.Single(static problem => problem.Message.StartsWith("COMMIT (or END)", StringComparison.Ordinal));
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, commit.Severity);
        Assert.AreEqual(2, commit.Location.Line, "after a variable's stand-in, the line is the file's");
        StringAssert.EndsWith(commit.Location.FilePath!, "project-post.sql");
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, problems.Single(static problem => problem.Message.StartsWith("BEGIN", StringComparison.Ordinal)).Severity);
        var vacuum = problems.Single(static problem => problem.Message.StartsWith("VACUUM", StringComparison.Ordinal));
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, vacuum.Severity);
        StringAssert.EndsWith(vacuum.Location.FilePath!, "tenant-pre.sql");
        Assert.HasCount(3, problems, string.Join(" | ", problems.Select(static problem => problem.Message)));
    }

    [TestMethod]
    public void ASyntaxErrorBesideAVariableIsReportedAtTheAuthorsPosition()
    {
        using var directory = new TempDirectory();
        var project = directory.Project(post: "ALTER ROLE app PASSWORD :'app_password';\nSELEC 1;\n");

        var syntax = DeployScriptCheck.CheckSyntax(project, file => new PgQueryParser().Parse(ScriptVariables.StandIn(file.Text))).Single();

        Assert.AreEqual(2, syntax.Location.Line, "the stand-in keeps every position the author's");
    }

    private static ChangeSet OneChange()
    {
        var table = new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE TABLE public.t (id int);")]).Tables.Values.Single();
        return NoChanges with { Added = [new AddedChange { NodeId = table.Key, NodeKind = ChangeNodeKind.Table, Node = table }] };
    }

    private static DatabaseModel LiveWithTable(string schema)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse($"CREATE TABLE {schema}.customers (id int);")]);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"hkmast-g290e-cli-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string Write(string name, string content)
        {
            var file = System.IO.Path.Combine(Path, name);
            File.WriteAllText(file, content);
            return file;
        }

        public PgProject Project(string post)
        {
            var script = ScriptIncludeExpander.Expand(Write("project-post.sql", post));
            return new PgProject("p", "1", [], Path, null, script.Root!.FilePath, [])
            {
                PostDeployScriptContent = script.Text,
                PostDeployScriptFiles = script.Files,
                PostDeployScriptParts = script.Root,
            };
        }

        public PgProjectTenants Tenants(string? pre = null, string? post = null)
            => new(Path, "tenant", TenantSource.Schemas)
            {
                PreDeploy = pre is null ? null : ScriptIncludeExpander.Expand(Write("tenant-pre.sql", pre)),
                PostDeploy = post is null ? null : ScriptIncludeExpander.Expand(Write("tenant-post.sql", post)),
            };

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

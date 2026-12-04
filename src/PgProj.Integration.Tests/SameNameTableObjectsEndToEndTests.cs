using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-374 against a real server. A constraint, a trigger and a policy of one table may share a name, since each kind has a namespace of its own; pgproj
/// crashed on such a project ("An item with the same key has already been added"), and on a database that has them. They now deploy and converge, are read
/// back and scaffolded by <c>init</c>, are dropped and created again around a change to the column they use, and are named as before in what pgproj prints.
/// </summary>
[TestClass]
public sealed class SameNameTableObjectsEndToEndTests
{
    private const string Sql = """
        CREATE TABLE public.t (x int CONSTRAINT chk CHECK (x > 0));
        CREATE FUNCTION public.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TRIGGER chk BEFORE UPDATE ON public.t FOR EACH ROW WHEN (NEW.x > 0) EXECUTE FUNCTION public.trg();
        ALTER TABLE public.t ENABLE ROW LEVEL SECURITY;
        CREATE POLICY chk ON public.t USING (x > 0);
        COMMENT ON CONSTRAINT chk ON public.t IS 'the constraint';
        COMMENT ON TRIGGER chk ON public.t IS 'the trigger';
        COMMENT ON POLICY chk ON public.t IS 'the policy';
        """;

    [TestMethod]
    public async Task AConstraintATriggerAndAPolicyOfOneNameDeployConvergeAndAreRebuiltAroundAColumnChange()
    {
        var databaseName = await CreateDatabaseAsync("g374");
        var projectDirectory = CreateProjectDirectory("g374");
        var scaffoldDatabase = await CreateDatabaseAsync("g374init");
        var scaffoldDirectory = Path.Combine(Path.GetTempPath(), "pgproj-g374-init-" + Guid.NewGuid().ToString("N"));
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, "build failed.\n" + built.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("chk:the constraint", await ScalarTextAsync(connectionString, "SELECT conname || ':' || obj_description(oid, 'pg_constraint') FROM pg_constraint WHERE conrelid = 'public.t'::regclass AND contype = 'c';"));
            Assert.AreEqual("chk:the trigger", await ScalarTextAsync(connectionString, "SELECT tgname || ':' || obj_description(oid, 'pg_trigger') FROM pg_trigger WHERE tgrelid = 'public.t'::regclass AND NOT tgisinternal;"));
            Assert.AreEqual("chk:the policy", await ScalarTextAsync(connectionString, "SELECT polname || ':' || obj_description(oid, 'pg_policy') FROM pg_policy WHERE polrelid = 'public.t'::regclass;"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, "the second publish failed.\n" + again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // init reads the three back from the database into a project that deploys the same objects to another database.
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--project", scaffoldProject, "--source-connection", connectionString);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);
            var scaffoldConnection = ConnectionStringFor(scaffoldDatabase);
            var republished = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnection, "--execute");
            Assert.AreEqual(0, republished.ExitCode, "publish of the scaffolded project failed.\n" + republished.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnection);

            // A change to the trigger alone is the trigger's, named as pgproj has always named it.
            var changedTrigger = Edit(Sql, "BEFORE UPDATE ON", "BEFORE INSERT OR UPDATE ON");
            WriteSchema(projectDirectory, changedTrigger);
            var json = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--format", "json");
            StringAssert.Contains(json.Output, "\"id\": \"public.t.chk\"");
            Assert.DoesNotContain("trigger:", json.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("policy:", json.Output, StringComparison.Ordinal);

            // PostgreSQL won't retype a column a policy or a trigger's WHEN uses, so both are dropped first and created again after; the CHECK moves with it.
            WriteSchema(projectDirectory, Edit(changedTrigger, "x int CONSTRAINT", "x bigint CONSTRAINT"));
            var retyped = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, retyped.ExitCode, "publish --execute of the column change failed.\n" + retyped.Output);
            Assert.DoesNotContain("trigger:", retyped.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("policy:", retyped.Output, StringComparison.Ordinal);
            Assert.AreEqual("bigint", await ScalarTextAsync(connectionString, "SELECT format_type(atttypid, atttypmod) FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attname = 'x';"));
            Assert.AreEqual("chk:the trigger", await ScalarTextAsync(connectionString, "SELECT tgname || ':' || obj_description(oid, 'pg_trigger') FROM pg_trigger WHERE tgrelid = 'public.t'::regclass AND NOT tgisinternal;"));
            Assert.AreEqual("chk:the policy", await ScalarTextAsync(connectionString, "SELECT polname || ':' || obj_description(oid, 'pg_policy') FROM pg_policy WHERE polrelid = 'public.t'::regclass;"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabase);
            TryDeleteDirectory(projectDirectory);
            TryDeleteDirectory(scaffoldDirectory);
        }
    }
}

using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-424 against a real server, on every version: a partition's index attached to a whole parent's under the name PostgreSQL gives a clone, but with something a clone
/// would not have (its own storage parameters, as GitLab's <c>fastupdate=false</c> GIN indexes; or a comment), is the partition's own. <c>init</c> writes it with its
/// <c>ATTACH</c>, so a publish of the scaffold gives it the same settings, and <c>diff</c> compares them. A plain clone is still left to the parent.
/// </summary>
[TestClass]
public sealed class CloneNamedPartitionIndexEndToEndTests
{
    private const string Source = """
        CREATE TABLE public.d (id integer, v tsvector) PARTITION BY HASH (id);
        CREATE TABLE public.d_00 PARTITION OF public.d FOR VALUES WITH (MODULUS 3, REMAINDER 0);
        CREATE TABLE public.d_01 PARTITION OF public.d FOR VALUES WITH (MODULUS 3, REMAINDER 1);
        CREATE TABLE public.d_02 PARTITION OF public.d FOR VALUES WITH (MODULUS 3, REMAINDER 2);
        CREATE INDEX d_00_v_idx ON public.d_00 USING gin (v) WITH (fastupdate = false);
        CREATE INDEX d_01_v_idx ON public.d_01 USING gin (v);
        CREATE INDEX d_02_v_idx ON public.d_02 USING gin (v);
        COMMENT ON INDEX public.d_02_v_idx IS 'its own';
        CREATE INDEX d_v ON ONLY public.d USING gin (v);
        ALTER INDEX public.d_v ATTACH PARTITION public.d_00_v_idx;
        ALTER INDEX public.d_v ATTACH PARTITION public.d_01_v_idx;
        ALTER INDEX public.d_v ATTACH PARTITION public.d_02_v_idx;

        """;

    private static string OptionsQuery(string index) => $"SELECT coalesce(array_to_string(reloptions, ','), '') FROM pg_class WHERE oid = 'public.{index}'::regclass";

    [TestMethod]
    public async Task InitWritesAnIndexWithACloneNameAndSettingsOfItsOwnAndPublishKeepsThem()
    {
        var sourceName = await CreateDatabaseAsync("g424s");
        var targetName = await CreateDatabaseAsync("g424t");
        var projectDirectory = CreateProjectDirectory("g424");
        try
        {
            var source = ConnectionStringFor(sourceName);
            await ExecuteAsync(source, Source);

            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", source, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            var files = string.Join("\n", Directory.GetFiles(scaffoldDirectory, "*.sql", SearchOption.AllDirectories).Select(File.ReadAllText));
            StringAssert.Contains(files, "ATTACH PARTITION public.d_00_v_idx");
            StringAssert.Contains(files, "ATTACH PARTITION public.d_02_v_idx");
            Assert.DoesNotContain("d_01_v_idx", files, "a plain clone is left to the parent's CREATE INDEX");
            await AssertDiffIsEmptyAsync(scaffoldProject, source);

            var target = ConnectionStringFor(targetName);
            var published = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", target, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            Assert.AreEqual("fastupdate=false", await ScalarTextAsync(target, OptionsQuery("d_00_v_idx")));
            Assert.AreEqual(string.Empty, await ScalarTextAsync(target, OptionsQuery("d_01_v_idx")));
            Assert.AreEqual("its own", await ScalarTextAsync(target, "SELECT coalesce(obj_description('public.d_02_v_idx'::regclass, 'pg_class'), '')"));
            Assert.AreEqual("d_v", await ScalarTextAsync(target, "SELECT inhparent::regclass::text FROM pg_inherits WHERE inhrelid = 'public.d_00_v_idx'::regclass"));
            await AssertDiffIsEmptyAsync(scaffoldProject, target);

            // diff compares what it now declares: the settings changed by hand are a change.
            await ExecuteAsync(target, "ALTER INDEX public.d_00_v_idx RESET (fastupdate);");
            var diff = await RunAsync("diff", "--project", scaffoldProject, "--target-connection", target);
            StringAssert.Contains(diff.Output, "d_00_v_idx");
        }
        finally
        {
            await DropDatabaseAsync(sourceName);
            await DropDatabaseAsync(targetName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

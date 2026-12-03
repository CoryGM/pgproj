using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-354 against a real server: an exclusion element's collation, operator class and ordering are deployed as written, a second publish proposes nothing,
/// and a constraint in the database that lacks them (as earlier versions deployed it) is found and corrected.
/// </summary>
[TestClass]
public sealed class ExclusionElementKeyEndToEndTests
{
    [TestMethod]
    [DataRow("n COLLATE \"C\" WITH =", "EXCLUDE USING btree (n COLLATE \"C\" WITH =)")]
    [DataRow("n text_pattern_ops WITH =", "EXCLUDE USING btree (n text_pattern_ops WITH =)")]
    [DataRow("(lower(n)) COLLATE \"C\" WITH =", "EXCLUDE USING btree (lower(n) COLLATE \"C\" WITH =)")]
    [DataRow("n DESC NULLS LAST WITH =", "EXCLUDE USING btree (n DESC NULLS LAST WITH =)")]
    [DataRow("(n COLLATE \"C\") WITH =", "EXCLUDE USING btree (n COLLATE \"C\" WITH =)")]
    public async Task TheElementIsDeployedAsWrittenAndALosingConstraintIsCorrected(string element, string stored)
    {
        var databaseName = await CreateDatabaseAsync("g354");
        var projectDirectory = CreateProjectDirectory("g354");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, $"CREATE TABLE public.t (id int, n text, CONSTRAINT t_ex EXCLUDE USING btree ({element}));\n");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(stored, await DefinitionAsync(connectionString));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // The constraint as earlier versions deployed it: the element alone.
            await ExecuteAsync(connectionString, "ALTER TABLE public.t DROP CONSTRAINT t_ex; ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING btree ("
                + (element.StartsWith("(lower", StringComparison.Ordinal) ? "(lower(n))" : "n") + " WITH =);");
            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, found.ExitCode, found.Output);
            var corrected = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, corrected.ExitCode, corrected.Output);
            Assert.AreEqual(stored, await DefinitionAsync(connectionString));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task GistElementsWithOperatorClassOptionsConvergeAndRoundTripThroughInit()
    {
        const string sql = """
            CREATE EXTENSION IF NOT EXISTS ltree;
            CREATE TABLE public.booking (room int4range, during tsrange, path ltree, n text,
                CONSTRAINT booking_ex EXCLUDE USING gist (room WITH =, during WITH &&),
                CONSTRAINT booking_path_ex EXCLUDE USING gist (path gist_ltree_ops (siglen = 100) WITH =),
                CONSTRAINT booking_n_ex EXCLUDE USING btree (n COLLATE "C" text_pattern_ops DESC NULLS LAST WITH =));

            """;
        var databaseName = await CreateDatabaseAsync("g354g");
        var scaffoldDatabaseName = await CreateDatabaseAsync("g354gs");
        var projectDirectory = CreateProjectDirectory("g354g");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, sql);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            var definitions = await DefinitionsAsync(connectionString);
            StringAssert.Contains(definitions, "gist_ltree_ops (siglen='100') WITH =");
            StringAssert.Contains(definitions, "n COLLATE \"C\" text_pattern_ops DESC NULLS LAST WITH =");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // Other options are another constraint.
            WriteSchema(projectDirectory, sql.Replace("siglen = 100", "siglen = 200", StringComparison.Ordinal));
            var changed = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, changed.ExitCode, changed.Output);
            WriteSchema(projectDirectory, sql);

            var scaffoldDirectory = Path.Combine(projectDirectory, "scaffold");
            var scaffoldProject = Path.Combine(scaffoldDirectory, "pgproj.json");
            var scaffolded = await RunAsync("init", "--source-connection", connectionString, "--output", scaffoldDirectory, "--project", scaffoldProject);
            Assert.AreEqual(0, scaffolded.ExitCode, scaffolded.Output);
            await AssertDiffIsEmptyAsync(scaffoldProject, connectionString);

            var scaffoldConnectionString = ConnectionStringFor(scaffoldDatabaseName);
            var deployedScaffold = await RunAsync("publish", "--project", scaffoldProject, "--target-connection", scaffoldConnectionString, "--execute");
            Assert.AreEqual(0, deployedScaffold.ExitCode, deployedScaffold.Output);
            Assert.AreEqual(definitions, await DefinitionsAsync(scaffoldConnectionString));
            await AssertDiffIsEmptyAsync(scaffoldProject, scaffoldConnectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(scaffoldDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task DefaultClassesBuiltInCollationsWithTheirSchemaAndAMixedCaseClassConverge()
    {
        // The written forms PostgreSQL stores without the class or the schema, on an index and on an exclusion constraint, and a class whose name must stay quoted.
        const string sql = """
            CREATE TABLE public.t (id int, n text, r int4range,
                CONSTRAINT t_text_ex EXCLUDE USING btree (n text_ops WITH =),
                CONSTRAINT t_range_ex EXCLUDE USING gist (r range_ops WITH &&),
                CONSTRAINT t_c_ex EXCLUDE USING btree (id WITH =, n COLLATE pg_catalog."C" WITH =),
                CONSTRAINT t_mixed_ex EXCLUDE USING btree (id WITH =, n "My_Ops" WITH =));
            CREATE INDEX t_text_idx ON public.t (n text_ops);
            CREATE INDEX t_c_idx ON public.t ((lower(n)) COLLATE pg_catalog."C");
            CREATE INDEX t_mixed_idx ON public.t (n public."My_Ops", id);

            """;
        var databaseName = await CreateDatabaseAsync("g354d");
        var projectDirectory = CreateProjectDirectory("g354d");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, "CREATE OPERATOR CLASS public.\"My_Ops\" FOR TYPE text USING btree AS OPERATOR 1 <, OPERATOR 2 <=, OPERATOR 3 =, OPERATOR 4 >=, OPERATOR 5 >, FUNCTION 1 bttextcmp(text, text);");
            WriteSchema(projectDirectory, sql);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            StringAssert.Contains(await DefinitionsAsync(connectionString), "n \"My_Ops\" WITH =");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            var plan = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, plan.ExitCode, plan.Output);
            Assert.IsFalse(plan.Output.Contains("EXCLUDE", StringComparison.Ordinal) || plan.Output.Contains("CREATE INDEX", StringComparison.Ordinal), "A second publish proposes nothing.\n" + plan.Output);

            // A class that is a default, but not the one the key uses, is another index: oid_ops on an int4 column orders negative numbers differently.
            WriteSchema(projectDirectory, sql + "CREATE INDEX t_id_idx ON public.t (id);\n");
            Assert.AreEqual(0, (await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute")).ExitCode);
            WriteSchema(projectDirectory, sql + "CREATE INDEX t_id_idx ON public.t (id oid_ops);\n");
            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, found.ExitCode, found.Output);
            var applied = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, applied.ExitCode, applied.Output);
            StringAssert.Contains(await ScalarTextAsync(connectionString, "SELECT pg_get_indexdef('public.t_id_idx'::regclass)"), "oid_ops");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static Task<string> DefinitionsAsync(string connectionString)
        => ScalarTextAsync(connectionString, "SELECT string_agg(conname || ': ' || pg_get_constraintdef(oid), E'\n' ORDER BY conname) FROM pg_constraint WHERE contype = 'x'");

    private static Task<string> DefinitionAsync(string connectionString)
        => ScalarTextAsync(connectionString, "SELECT pg_get_constraintdef(oid) FROM pg_constraint WHERE conname = 't_ex'");
}

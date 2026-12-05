using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-366 against a real server: an exclusion constraint's <c>WHERE</c> and its element expressions, a publication's row filter, and an extended statistics
/// object's expressions are compared as PostgreSQL prints them, the project's rendered by the server the same way (a temporary copy of the table, a scratch
/// publication, a temporary statistics object, in a transaction that is always rolled back), so each converges after <c>publish</c>, where before every
/// <c>diff</c> reported it changed and every <c>publish</c> dropped and created it again. Another expression is still a change, both ways.
/// </summary>
[TestClass]
public sealed class ServerRenderedExpressionEndToEndTests
{
    // The collation is made before publish: a constraint whose WHERE uses it is not yet ordered after it (a defect of its own).
    private const string Collation = """
        CREATE SCHEMA app;
        CREATE COLLATION app.ci (provider = libc, locale = 'C');

        """;

    private const string Prelude = """
        CREATE SCHEMA app;
        CREATE COLLATION app.ci (provider = libc, locale = 'C');
        CREATE TYPE app.st AS ENUM ('on', 'off');
        CREATE TABLE app.t (id integer NOT NULL, a integer, status text, n text, code character(3), flag character(1), st app.st, d date, name text, amount numeric);

        """;

    [TestMethod]
    [DataRow("EXCLUDE USING btree (id WITH =) WHERE (status = 'live')")]
    [DataRow("EXCLUDE USING btree (id WITH =) WHERE (a = ANY (ARRAY[1, 2]))")]
    [DataRow("EXCLUDE USING btree (id WITH =) WHERE (a>0)")]
    [DataRow("EXCLUDE USING btree (id WITH =) WHERE (n COLLATE app.ci <> '')")]
    [DataRow("EXCLUDE USING btree (id WITH =) WHERE (flag = 'Y' AND st = 'on' AND d > '2024-01-01')")]
    [DataRow("EXCLUDE USING btree ((lower(code)) WITH =)")]
    [DataRow("EXCLUDE USING btree ((amount * -1.5) WITH =)")]
    [DataRow("EXCLUDE USING btree (id WITH =, (lower(code)) WITH =) WHERE (name SIMILAR TO 'a%')")]
    public async Task AnExclusionConstraintConverges(string constraint)
        => await AssertConvergesAsync($"ALTER TABLE app.t ADD CONSTRAINT t_ex {constraint};\n");

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    [DataRow("flag = 'Y'")]
    [DataRow("d = '2024-01-01'")]
    [DataRow("name SIMILAR TO 'a%'")]
    [DataRow("a = ANY (ARRAY[1, 2]) AND status <> 'x'")]
    [DataRow("lower(code) = 'abc'")]
    public async Task APublicationRowFilterConverges(string filter)
        => await AssertConvergesAsync($"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({filter});\n");

    [TestMethod]
    [DataRow("(amount * -1.5)")]
    [DataRow("(lower(code))")]
    [DataRow("(lower(code)), (amount * -1.5), (d - '2024-01-01')")]
    [DataRow("(st = 'on'), (flag || 'x')")]
    public async Task AStatisticsObjectConverges(string expressions)
        => await AssertConvergesAsync($"CREATE STATISTICS app.t_stat ON {expressions} FROM app.t;\n");

    [TestMethod]
    [DataRow("ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (status = 'live');\n", "ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (status = 'Live');\n", "t_ex")]
    [DataRow("ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (n COLLATE app.ci <> '');\n", "ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (n <> '');\n", "t_ex")]
    [DataRow("ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree ((lower(code)) WITH =);\n", "ALTER TABLE app.t ADD CONSTRAINT t_ex EXCLUDE USING btree ((upper(code)) WITH =);\n", "t_ex")]
    [DataRow("CREATE STATISTICS app.t_stat ON (amount * -1.5) FROM app.t;\n", "CREATE STATISTICS app.t_stat ON (amount * 1.5) FROM app.t;\n", "t_stat")]
    [DataRow("CREATE STATISTICS app.t_stat ON (lower(code)) FROM app.t;\n", "CREATE STATISTICS app.t_stat ON (upper(code)) FROM app.t;\n", "t_stat")]
    public async Task ADifferentExpressionIsStillAChangeBothWays(string first, string second, string name)
    {
        await AssertChangedAsync(first, second, name);
        await AssertChangedAsync(second, first, name);
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    [DataRow("flag = 'Y'", "flag = 'N'")]
    [DataRow("d = '2024-01-01'", "d = '2024-01-02'")]
    [DataRow("name SIMILAR TO 'a%'", "name SIMILAR TO 'b%'")]
    public async Task ADifferentRowFilterIsStillAChangeBothWays(string first, string second)
    {
        await AssertChangedAsync($"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({first});\n", $"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({second});\n", "pub_t");
        await AssertChangedAsync($"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({second});\n", $"CREATE PUBLICATION pub_t FOR TABLE app.t WHERE ({first});\n", "pub_t");
    }

    private static async Task AssertConvergesAsync(string sql)
    {
        var databaseName = await CreateDatabaseAsync("g366");
        var projectDirectory = CreateProjectDirectory("g366");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Collation);
            WriteSchema(projectDirectory, Prelude + sql);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A second publish has nothing to do.
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.IsFalse(again.Output.Contains("DROP ", StringComparison.Ordinal), again.Output);
            var executed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, executed.ExitCode, executed.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static async Task AssertChangedAsync(string live, string project, string name)
    {
        var databaseName = await CreateDatabaseAsync("g366c");
        var projectDirectory = CreateProjectDirectory("g366c");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Prelude + live);
            WriteSchema(projectDirectory, Prelude + project);

            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, found.ExitCode, found.Output);
            StringAssert.Contains(found.Output, name);

            // publish makes the change, and then there is nothing left.
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

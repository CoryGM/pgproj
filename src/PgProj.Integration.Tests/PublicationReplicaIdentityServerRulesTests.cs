using Npgsql;
using PgProj.Parser;
using PgProj.Semantics;
using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-402 against a real server (15 to 18 agree): a row filter on a column outside the table's replica identity is accepted by <c>CREATE PUBLICATION</c>,
/// <c>ALTER PUBLICATION</c>, and <c>ALTER TABLE ... REPLICA IDENTITY</c>; the table's own <c>UPDATE</c> or <c>DELETE</c> then fails with
/// <c>42P10 cannot update table</c> or <c>cannot delete from table</c> (a table with no replica identity key and no row filter: <c>55000 ... does not have a replica identity</c>), for the commands the publication publishes only. So <c>build</c> warns, and the warning
/// appears exactly when the server later fails the statement.
/// </summary>
[TestClass]
public sealed class PublicationReplicaIdentityServerRulesTests
{
    private static readonly (string Name, string Ddl)[] Tables =
    [
        ("pk", "CREATE TABLE pk (id int PRIMARY KEY, region text, other text);"),
        ("nopk", "CREATE TABLE nopk (id int, region text, other text);"),
        ("idx", "CREATE TABLE idx (id int NOT NULL, region text NOT NULL, other text); CREATE UNIQUE INDEX idx_u ON idx (id, region); ALTER TABLE idx REPLICA IDENTITY USING INDEX idx_u;"),
        ("idxpart", "CREATE TABLE idxpart (id int NOT NULL, region text NOT NULL, other text); CREATE UNIQUE INDEX idxpart_u ON idxpart (id); ALTER TABLE idxpart REPLICA IDENTITY USING INDEX idxpart_u;"),
        ("fulltable", "CREATE TABLE fulltable (id int PRIMARY KEY, region text, other text); ALTER TABLE fulltable REPLICA IDENTITY FULL;"),
        ("nothing", "CREATE TABLE nothing (id int PRIMARY KEY, region text, other text); ALTER TABLE nothing REPLICA IDENTITY NOTHING;"),
    ];

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task TheServerFailsTheTablesUpdateOrDeleteOnlyForThePublishedCommandsAndTheBuildWarnsExactlyThen()
    {
        var databaseName = await CreateDatabaseAsync("g402");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            foreach (var (name, ddl) in Tables)
            {
                await ExecuteAsync(connectionString, ddl + $" INSERT INTO {name} (id, region) VALUES (1, 'eu');");
            }

            var ddlAll = string.Join(' ', Tables.Select(static table => table.Ddl));
            var mismatches = new List<string>();
            foreach (var publish in new[] { "insert, update, delete", "insert", "insert, update", "insert, delete", "truncate" })
            {
                foreach (var (name, _) in Tables)
                {
                    foreach (var filter in new[] { "region = 'eu'", "id > 0", "" })
                    {
                        var publication = $"CREATE PUBLICATION p FOR TABLE {name} {(filter.Length == 0 ? string.Empty : $"WHERE ({filter})")} WITH (publish = '{publish}');";
                        var created = await TryAsync(connectionString, publication);
                        var update = await TryAsync(connectionString, $"UPDATE {name} SET other = 'x';");
                        var delete = await TryAsync(connectionString, $"DELETE FROM {name} WHERE false;");
                        await TryAsync(connectionString, "DROP PUBLICATION p;");

                        var label = $"{publish} | {name} | {filter}";
                        if (created is not null)
                        {
                            mismatches.Add($"{label}: CREATE PUBLICATION refused: {created}");
                        }

                        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(ddlAll + publication)]);
                        var warning = model.Diagnostics.SingleOrDefault(static d => d.Message.Contains("replica identity", StringComparison.Ordinal));
                        // The server names the failing statement; the build names the published commands.
                        var expected = new[] { (update, "cannot update table"), (delete, "cannot delete from table") };
                        foreach (var (error, text) in expected)
                        {
                            if (error is not null && !error.StartsWith("42P10 " + text, StringComparison.Ordinal) && !error.StartsWith("55000 " + text, StringComparison.Ordinal))
                            {
                                mismatches.Add($"{label}: unexpected {error}");
                            }
                        }

                        var serverFails = update is not null || delete is not null;
                        if (serverFails != (warning is not null))
                        {
                            mismatches.Add($"{label}: server {(serverFails ? "fails" : "succeeds")}, build {(warning is null ? "is silent" : "warns")}");
                        }
                        else if (warning is not null && model.HasErrors)
                        {
                            mismatches.Add($"{label}: the build reports an error");
                        }
                    }
                }
            }

            Assert.AreEqual(0, mismatches.Count, string.Join(Environment.NewLine, mismatches));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task ThePublicationAndTheIdentityCanBeChangedInAnyOrderAndTheFailureComesAtTheStatement()
    {
        var databaseName = await CreateDatabaseAsync("g402b");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, "CREATE TABLE t (id int PRIMARY KEY, region text, other text); CREATE PUBLICATION p WITH (publish = 'insert, update');");

            // Nothing refuses the filter or the later changes; the statement does, and only for a published command.
            Assert.IsNull(await TryAsync(connectionString, "ALTER PUBLICATION p ADD TABLE t WHERE (region = 'eu');"));
            Assert.IsNull(await TryAsync(connectionString, "ALTER TABLE t REPLICA IDENTITY NOTHING;"));
            Assert.IsNull(await TryAsync(connectionString, "ALTER TABLE t REPLICA IDENTITY DEFAULT;"));
            StringAssert.StartsWith(await TryAsync(connectionString, "UPDATE t SET other = 'x';"), "42P10 cannot update table \"t\"");
            Assert.IsNull(await TryAsync(connectionString, "DELETE FROM t;"));
            Assert.IsNull(await TryAsync(connectionString, "ALTER PUBLICATION p SET (publish = 'insert');"));
            Assert.IsNull(await TryAsync(connectionString, "UPDATE t SET other = 'x';"));
            Assert.IsNull(await TryAsync(connectionString, "ALTER PUBLICATION p SET (publish = 'insert, update, delete');"));
            StringAssert.StartsWith(await TryAsync(connectionString, "DELETE FROM t;"), "42P10 cannot delete from table \"t\"");
            Assert.IsNull(await TryAsync(connectionString, "ALTER TABLE t REPLICA IDENTITY FULL;"));
            Assert.IsNull(await TryAsync(connectionString, "UPDATE t SET other = 'x';"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task BuildWarnsPublishSucceedsAndTheApplicationsUpdateThenFails()
    {
        var databaseName = await CreateDatabaseAsync("g402e");
        var projectDirectory = CreateProjectDirectory("g402e");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE SCHEMA app;
                CREATE TABLE app.t (id int PRIMARY KEY, region text);
                CREATE PUBLICATION p FOR TABLE app.t WHERE (region = 'eu');
                """);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "The publication p, table app.t: its row filter uses the column region, which is not in the replica identity");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await ExecuteAsync(connectionString, "INSERT INTO app.t VALUES (1, 'eu');");
            StringAssert.StartsWith(await TryAsync(connectionString, "UPDATE app.t SET region = 'us';"), "42P10 cannot update table \"t\"");

            // Stating the identity clears the warning, and the update works.
            WriteSchema(projectDirectory, """
                CREATE SCHEMA app;
                CREATE TABLE app.t (id int PRIMARY KEY, region text);
                ALTER TABLE app.t REPLICA IDENTITY FULL;
                CREATE PUBLICATION p FOR TABLE app.t WHERE (region = 'eu');
                """);
            var fixedBuild = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, fixedBuild.ExitCode, fixedBuild.Output);
            Assert.IsFalse(fixedBuild.Output.Contains("replica identity", StringComparison.Ordinal), fixedBuild.Output);
            var fixedPublish = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, fixedPublish.ExitCode, fixedPublish.Output);
            Assert.IsNull(await TryAsync(connectionString, "UPDATE app.t SET region = 'us';"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task ForAllTablesAndForTablesInSchemaCoverEveryTableAndTheBuildWarnsForEachKeylessOne()
    {
        var databaseName = await CreateDatabaseAsync("g403");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            const string ddl = "CREATE SCHEMA app; CREATE SCHEMA other; "
                + "CREATE TABLE app.keyless (a int); CREATE TABLE app.keyed (id int PRIMARY KEY); CREATE UNLOGGED TABLE app.scratch (a int); CREATE TABLE other.log (a int);";
            await ExecuteAsync(connectionString, ddl + " INSERT INTO app.keyless VALUES (1); INSERT INTO app.keyed VALUES (1); INSERT INTO app.scratch VALUES (1); INSERT INTO other.log VALUES (1);");

            // FOR ALL TABLES: every keyless table fails its UPDATE; the keyed one and the unlogged one (never published) do not.
            await ExecuteAsync(connectionString, "CREATE PUBLICATION p FOR ALL TABLES;");
            StringAssert.StartsWith(await TryAsync(connectionString, "UPDATE app.keyless SET a = 2;"), "55000 cannot update table \"keyless\"");
            StringAssert.StartsWith(await TryAsync(connectionString, "DELETE FROM other.log;"), "55000 cannot delete from table \"log\"");
            Assert.IsNull(await TryAsync(connectionString, "UPDATE app.keyed SET id = 2;"));
            Assert.IsNull(await TryAsync(connectionString, "UPDATE app.scratch SET a = 2;"));
            var all = new SemanticPipeline().Execute([new PgQueryParser().Parse(ddl + "CREATE PUBLICATION p FOR ALL TABLES;")]);
            CollectionAssert.AreEquivalent(new[] { "app.keyless", "other.log" }, KeylessTables(all));
            await ExecuteAsync(connectionString, "DROP PUBLICATION p;");

            // FOR TABLES IN SCHEMA app: only that schema's tables.
            await ExecuteAsync(connectionString, "CREATE PUBLICATION p FOR TABLES IN SCHEMA app;");
            StringAssert.StartsWith(await TryAsync(connectionString, "UPDATE app.keyless SET a = 2;"), "55000 cannot update table \"keyless\"");
            Assert.IsNull(await TryAsync(connectionString, "UPDATE other.log SET a = 2;"));
            var schema = new SemanticPipeline().Execute([new PgQueryParser().Parse(ddl + "CREATE PUBLICATION p FOR TABLES IN SCHEMA app;")]);
            CollectionAssert.AreEquivalent(new[] { "app.keyless" }, KeylessTables(schema));
            await ExecuteAsync(connectionString, "DROP PUBLICATION p;");

            // Insert-only: nothing fails, and the build is quiet.
            await ExecuteAsync(connectionString, "CREATE PUBLICATION p FOR ALL TABLES WITH (publish = 'insert');");
            Assert.IsNull(await TryAsync(connectionString, "UPDATE app.keyless SET a = 3;"));
            Assert.IsNull(await TryAsync(connectionString, "DELETE FROM other.log;"));
            var insertOnly = new SemanticPipeline().Execute([new PgQueryParser().Parse(ddl + "CREATE PUBLICATION p FOR ALL TABLES WITH (publish = 'insert');")]);
            Assert.AreEqual(0, KeylessTables(insertOnly).Length);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task BuildWarnsAboutAKeylessTablePublishSucceedsAndTheUpdateFailsUntilTheTableHasAKey()
    {
        var databaseName = await CreateDatabaseAsync("g403e");
        var projectDirectory = CreateProjectDirectory("g403e");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE SCHEMA app;
                CREATE TABLE app.log (at timestamptz, msg text);
                CREATE PUBLICATION p FOR TABLE app.log;
                """);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            StringAssert.Contains(built.Output, "The publication p, table app.log: the table has no replica identity key");

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await ExecuteAsync(connectionString, "INSERT INTO app.log VALUES (now(), 'a');");
            StringAssert.StartsWith(await TryAsync(connectionString, "UPDATE app.log SET msg = 'b';"), "55000 cannot update table \"log\"");

            WriteSchema(projectDirectory, """
                CREATE SCHEMA app;
                CREATE TABLE app.log (at timestamptz, msg text);
                ALTER TABLE app.log REPLICA IDENTITY FULL;
                CREATE PUBLICATION p FOR TABLE app.log;
                """);
            var fixedBuild = await RunAsync("build", "--project", projectFile);
            Assert.IsFalse(fixedBuild.Output.Contains("replica identity", StringComparison.Ordinal), fixedBuild.Output);
            var fixedPublish = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, fixedPublish.ExitCode, fixedPublish.Output);
            Assert.IsNull(await TryAsync(connectionString, "UPDATE app.log SET msg = 'b';"));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static string[] KeylessTables(DatabaseModel model)
        => [.. model.Diagnostics.Where(static d => d.Message.Contains("has no replica identity key", StringComparison.Ordinal)).Select(static d => d.Message.Split("table ")[1].Split(':')[0])];

    private static async Task<string?> TryAsync(string connectionString, string sql)
    {
        try
        {
            await ExecuteAsync(connectionString, sql);
            return null;
        }
        catch (PostgresException exception)
        {
            return $"{exception.SqlState} {exception.MessageText}";
        }
    }
}

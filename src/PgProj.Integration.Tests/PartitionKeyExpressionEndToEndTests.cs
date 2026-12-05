using Npgsql;
using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-365 against a real server: a partition key written as an expression is compared as PostgreSQL stores it, by its <c>pg_get_partkeydef</c> rendering on both
/// sides (the project's key put on a temporary copy of the live table), so it converges after <c>publish</c>. Before, the written text was compared with the
/// server's, every <c>diff</c> reported the key changed, and every later <c>publish --execute</c> was refused for a partition key change.
/// </summary>
[TestClass]
public sealed class PartitionKeyExpressionEndToEndTests
{
    private const string Prelude = """
        CREATE SCHEMA app;
        CREATE FUNCTION app.int_eq(integer, integer) RETURNS boolean LANGUAGE sql IMMUTABLE AS 'SELECT $1 = $2';
        CREATE OPERATOR app.=== (LEFTARG = integer, RIGHTARG = integer, FUNCTION = app.int_eq);
        CREATE TEXT SEARCH CONFIGURATION app.cfg (COPY = pg_catalog.simple);

        """;

    [TestMethod]
    [DataRow("LIST ((lower(name)))")]
    [DataRow("LIST (LOWER(name))")]
    [DataRow("RANGE (date_trunc('month', ts))")]
    [DataRow("LIST ((id+1))")]
    [DataRow("LIST ((id OPERATOR(app.===) 1))")]
    [DataRow("LIST ((to_tsvector('app.cfg', name)))")]
    [DataRow("LIST ((to_tsvector('app.cfg'::regconfig, name)))")]
    [DataRow("LIST ((name))")]
    [DataRow("LIST ((lower(name) COLLATE \"C\"))")]
    [DataRow("RANGE (id, (lower(name)), ts)")]
    public async Task AnExpressionKeyConverges(string key)
    {
        var databaseName = await CreateDatabaseAsync("g365");
        var projectDirectory = CreateProjectDirectory("g365");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            // The operator and the configuration first: a key that uses them is not yet ordered after them (reported separately).
            await ExecuteAsync(connectionString, Prelude);
            WriteSchema(projectDirectory, Table(key));

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A second publish is not refused for a partition key change, and has nothing to do.
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.IsFalse(again.Output.Contains("partition key", StringComparison.OrdinalIgnoreCase), again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    [DataRow("LIST ((lower(name)))", "LIST ((upper(name)))")]
    [DataRow("LIST ((id+1))", "LIST ((id+2))")]
    [DataRow("RANGE (date_trunc('month', ts))", "RANGE (date_trunc('year', ts))")]
    [DataRow("LIST ((to_tsvector('app.cfg', name)))", "LIST ((to_tsvector('simple', name)))")]
    [DataRow("LIST ((id OPERATOR(app.===) 1))", "LIST ((id OPERATOR(app.===) 2))")]
    [DataRow("LIST ((lower(name) COLLATE \"C\"))", "LIST ((lower(name)))")]
    public async Task ADifferentKeyIsStillAChangeBothWays(string first, string second)
    {
        await AssertKeyChangedAsync(first, second);
        await AssertKeyChangedAsync(second, first);
    }

    [TestMethod]
    [DataRow("LIST ((lower(name)))")]
    [DataRow("LIST (LOWER(name))")]
    [DataRow("RANGE (date_trunc('month', ts))")]
    [DataRow("LIST ((id+1))")]
    [DataRow("LIST ((id OPERATOR(app.===) 1))")]
    [DataRow("LIST ((to_tsvector('app.cfg', name)))")]
    [DataRow("LIST ((to_tsvector('app.cfg'::regconfig, name)))")]
    [DataRow("RANGE (id, (lower(name)), ts)")]
    public async Task WithoutTheRenderingTheCanonicalFormMatchesWhatTheServerPrints(string key)
    {
        // The fallback when the project's key cannot be rendered (a lock not granted, a column the database lacks): the live key as pg_get_partkeydef prints
        // it, against the project's as written, each by its canonical tree.
        var databaseName = await CreateDatabaseAsync("g365f");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            await ExecuteAsync(connectionString, Table(key));
            var parser = new PgProj.Parser.PgQueryParser();
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            var live = await new PgProj.Core.LiveDatabaseModelLoader(parser, new PgProj.Semantics.SemanticBuilder()).LoadAsync(connection, CancellationToken.None);
            var project = new PgProj.Semantics.SemanticBuilder().Build([parser.Parse(Table(key))]);

            Assert.IsNotNull(live.Tables["app.p"].ServerRenderedPartitionKey, "the live table carries the key it was read with");
            Assert.IsNull(project.Tables["app.p"].ServerRenderedPartitionKey);
            var diff = new PgProj.Diff.DiffEngine().Diff(live, project);
            Assert.IsFalse(
                diff.Modified.Any(static change => change.NodeId == "app.p"),
                string.Join("; ", diff.Modified.SelectMany(static change => change.Details).Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}")));
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
        }
    }

    private static async Task AssertKeyChangedAsync(string live, string project)
    {
        var databaseName = await CreateDatabaseAsync("g365c");
        var projectDirectory = CreateProjectDirectory("g365c");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, Table(live));
            WriteSchema(projectDirectory, Table(project));

            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, found.ExitCode, found.Output);
            StringAssert.Contains(found.Output, "Partition key");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    private static string Table(string key)
        => Prelude + $"CREATE TABLE app.p (id integer, name text, ts timestamp) PARTITION BY {key};\n";
}

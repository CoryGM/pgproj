using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-377 against a real server. <c>ID</c> (unquoted, so <c>id</c>) and <c>"ID"</c> are two columns; <c>"ID"</c> used to be given the DEFAULT or generated
/// expression of <c>ID</c>, in <c>CREATE TABLE</c> and in <c>ALTER TABLE ... ADD COLUMN</c>, and <c>publish</c> deployed it. Each column now keeps its own.
/// </summary>
[TestClass]
public sealed class CaseDistinctColumnDefaultEndToEndTests
{
    private const string Sql = """
        CREATE TABLE public.t (
            ID int DEFAULT 1,
            "ID" int DEFAULT 2,
            G int GENERATED ALWAYS AS (ID * 10) STORED,
            "G" int GENERATED ALWAYS AS ("ID" * 100) STORED
        );
        ALTER TABLE public.t ADD COLUMN c text DEFAULT 'lower', ADD COLUMN "C" text DEFAULT 'upper';
        """;

    [TestMethod]
    public async Task ColumnsWhoseNamesDifferOnlyByCaseKeepTheirOwnDefaultsAndExpressions()
    {
        var databaseName = await CreateDatabaseAsync("g377");
        var projectDirectory = CreateProjectDirectory("g377");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            Assert.AreEqual(
                "C='upper'::text|G=(\"ID\" * 100)|ID=2|c='lower'::text|g=(id * 10)|id=1",
                await ScalarTextAsync(connectionString, """
                    SELECT string_agg(a.attname || '=' || pg_get_expr(d.adbin, d.adrelid), '|' ORDER BY a.attname COLLATE "C")
                    FROM pg_attrdef d JOIN pg_attribute a ON a.attrelid = d.adrelid AND a.attnum = d.adnum
                    WHERE d.adrelid = 'public.t'::regclass;
                    """));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, "the second publish failed.\n" + again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

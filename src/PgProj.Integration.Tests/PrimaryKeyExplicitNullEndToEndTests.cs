using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-425 against a real server, on every version: a column written <c>NULL</c> beside a table-level primary key that names it is <c>NOT NULL</c>, as PostgreSQL
/// makes it (listmonk's <c>subscriber_lists.list_id</c>). Before, the first publish worked, then <c>diff</c> reported the column changed forever and every later
/// publish failed on <c>ALTER COLUMN ... DROP NOT NULL</c> (42P16: the column is in a primary key).
/// </summary>
[TestClass]
public sealed class PrimaryKeyExplicitNullEndToEndTests
{
    private const string Schema = """
        CREATE TABLE public.l (id integer PRIMARY KEY);
        CREATE TABLE public.sl (s integer, l integer NULL REFERENCES public.l (id), note text NULL, PRIMARY KEY (s, l));
        CREATE TABLE public.k (id bigint NULL, v text);
        ALTER TABLE public.k ADD PRIMARY KEY (id);

        """;

    [TestMethod]
    public async Task AColumnWrittenNullInAPrimaryKeyConvergesAndPublishesAgain()
    {
        var databaseName = await CreateDatabaseAsync("g425");
        var projectDirectory = CreateProjectDirectory("g425");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("sl.l:true,sl.note:false,sl.s:true,k.id:true", await ScalarTextAsync(connectionString, """
                SELECT string_agg(attrelid::regclass::text || '.' || attname || ':' || attnotnull, ',' ORDER BY attrelid::regclass::text DESC, attname)
                FROM pg_attribute WHERE attrelid IN ('public.sl'::regclass, 'public.k'::regclass) AND attnum > 0 AND NOT attisdropped AND attname <> 'v'
                """));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A second publish plans nothing, so it no longer fails dropping the key's NOT NULL.
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("DROP NOT NULL", again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A column written NULL outside the key is still nullable: making it NOT NULL by hand is a change.
            await ExecuteAsync(connectionString, "ALTER TABLE public.sl ALTER COLUMN note SET NOT NULL;");
            var diff = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            StringAssert.Contains(diff.Output, "public.sl.note");
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

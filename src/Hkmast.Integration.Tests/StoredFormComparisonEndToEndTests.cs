using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-480 against a real server. Domain CHECKs that PostgreSQL stores without a cast of <c>VALUE</c> to its own type, or with a <c>::text</c> of its own; a typed
/// table whose <c>WITH OPTIONS COLLATE</c> PostgreSQL ignores; and a routine whose string constant changes only in white space. The project publishes and
/// re-diffs empty, and the constant's change is published, as PostgreSQL keeps a constant exactly.
/// </summary>
[TestClass]
public sealed class StoredFormComparisonEndToEndTests
{
    private const string Schema = """
        CREATE DOMAIN public.d1 AS int4 CHECK (VALUE::integer > 0);
        CREATE DOMAIN public.d2 AS varchar CHECK (VALUE <> '');
        CREATE DOMAIN public.d3 AS varchar(5) CHECK (VALUE::varchar <> '');
        CREATE DOMAIN public.d4 AS public.d2 CHECK (VALUE <> 'x');
        CREATE TYPE public.pair AS (x integer, y text COLLATE "C");
        CREATE TABLE public.t OF public.pair (y WITH OPTIONS COLLATE "POSIX" NOT NULL);
        CREATE TABLE public.ck (c varchar(5) CONSTRAINT ck_c CHECK (c::varchar <> ''));
        CREATE FUNCTION public.f() RETURNS text LANGUAGE plpgsql AS $$ BEGIN RETURN '{0}'; END $$;
        """;

    [TestMethod]
    public async Task DefinitionsPostgreSqlStoresAnotherWayConvergeAndAConstantsWhiteSpaceIsPublished()
    {
        var databaseName = await CreateDatabaseAsync("g480");
        var projectDirectory = CreateProjectDirectory("g480");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema.Replace("{0}", "A  B", StringComparison.Ordinal));

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("C", await ScalarTextAsync(connectionString, "SELECT c.collname::text FROM pg_attribute a JOIN pg_collation c ON c.oid = a.attcollation WHERE a.attrelid = 'public.t'::regclass AND a.attname = 'y';"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Schema.Replace("{0}", "A B", StringComparison.Ordinal));
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, changed.ExitCode, "the second publish failed.\n" + changed.Output);
            Assert.AreEqual("A B", await ScalarTextAsync(connectionString, "SELECT public.f();"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

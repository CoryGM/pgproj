using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-409 against a real server. <c>fr</c> and <c>"FR"</c> are two range types, each with a multirange of its own (<c>fr_multirange</c> and
/// <c>"FR_multirange"</c>). A table's column of a multirange was tied to a range type without regard to case, so the table could be created before the
/// range type that makes its multirange and the publish failed with "type does not exist".
/// </summary>
[TestClass]
public sealed class CaseTwinMultirangeEndToEndTests
{
    [TestMethod]
    public async Task ATableDeclaredBeforeRangeTypesWhoseNamesDifferOnlyInCaseIsCreatedAfterTheRightOnesAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g409");
        var projectDirectory = CreateProjectDirectory("g409");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, """
                CREATE TABLE public.a_t (lower_m fr_multirange, upper_m public."FR_multirange");
                CREATE TYPE public.fr AS RANGE (subtype = float8);
                CREATE TYPE public."FR" AS RANGE (subtype = float8);
                """);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");

            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual(
                "lower_m:fr_multirange upper_m:\"FR_multirange\"",
                await ScalarTextAsync(connectionString, "SELECT string_agg(attname || ':' || format_type(atttypid, NULL), ' ' ORDER BY attnum) FROM pg_attribute WHERE attrelid = 'public.a_t'::regclass AND attnum > 0"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            Assert.AreEqual(0, again.ExitCode, again.Output);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

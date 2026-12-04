using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-364 against a real server: expressions where PostgreSQL casts an integer constant to <c>numeric</c> itself (a numeric column compared with or multiplied by a
/// constant, <c>IN</c>, <c>COALESCE</c>) converge as written, and a cast the author wrote that changes the meaning (<c>a / 2::numeric</c> against <c>a / 2</c>) is
/// a change that <c>publish</c> deploys.
/// </summary>
[TestClass]
public sealed class NumericCastEndToEndTests
{
    private static string Schema(string divided, string filter)
        => $"""
            CREATE DOMAIN public.amount AS numeric(10,2);
            CREATE TABLE public.t (id int PRIMARY KEY, a int, x numeric(10,2), m public.amount);
            CREATE STATISTICS public.s_plain ON (x * 2), (coalesce(x, 0)), (m * 2), id FROM public.t;
            CREATE STATISTICS public.s_divided ON ({divided}), id FROM public.t;
            CREATE PUBLICATION p FOR TABLE public.t WHERE ({filter});
            """;

    private const string Catalog =
        "SELECT pg_get_statisticsobjdef_expressions(s.oid)::text || '|' || (SELECT pg_get_expr(r.prqual, r.prrelid) FROM pg_publication_rel r WHERE r.prrelid = 'public.t'::regclass) "
        + "FROM pg_statistic_ext s WHERE s.stxname = 's_divided';";

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task ACastPostgreSqlAddsConvergesAndACastThatChangesTheMeaningIsDeployed()
    {
        var databaseName = await CreateDatabaseAsync("g364");
        var projectDirectory = CreateProjectDirectory("g364");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema("a / 2::numeric", "x > 0 AND x * 2 > 1 AND (a / 2::numeric) > 0"));

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual(
                "{\"((a)::numeric / (2)::numeric)\"}|((x > (0)::numeric) AND ((x * (2)::numeric) > (1)::numeric) AND (((a)::numeric / (2)::numeric) > (0)::numeric))",
                await ScalarTextAsync(connectionString, Catalog));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // The author's cast is dropped: integer division now, which publish deploys.
            WriteSchema(projectDirectory, Schema("a / 2", "x > 0 AND x * 2 > 1 AND (a / 2) > 0"));
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, changed.ExitCode, "publish --execute failed.\n" + changed.Output);
            Assert.AreEqual(
                "{\"(a / 2)\"}|((x > (0)::numeric) AND ((x * (2)::numeric) > (1)::numeric) AND ((a / 2) > 0))",
                await ScalarTextAsync(connectionString, Catalog));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

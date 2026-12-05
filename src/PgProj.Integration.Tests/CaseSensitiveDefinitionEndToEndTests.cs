using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-363 against a real server: a publication's row filter, an aggregate's initial value, and a text search configuration's dictionary changed only in letter case
/// (a string literal, or a name that only quoting sets apart) are deployed and converge, and the same definitions written with keywords and unquoted names in
/// another case are no change.
/// </summary>
[TestClass]
public sealed class CaseSensitiveDefinitionEndToEndTests
{
    private static string Schema(string filter, string initialValue, string dictionary)
        => $"""
            CREATE TABLE public.t (id int PRIMARY KEY, status text, flag boolean, "Flag" boolean);
            CREATE PUBLICATION p FOR TABLE public.t WHERE ({filter});
            CREATE AGGREGATE public.cat(text) (SFUNC = textcat, STYPE = text, INITCOND = '{initialValue}');
            CREATE TEXT SEARCH DICTIONARY public.syn (TEMPLATE = simple);
            CREATE TEXT SEARCH DICTIONARY public."Syn" (TEMPLATE = simple);
            CREATE TEXT SEARCH CONFIGURATION public.cfg (PARSER = "default");
            ALTER TEXT SEARCH CONFIGURATION public.cfg ADD MAPPING FOR word WITH {dictionary};
            """;

    private const string Catalog =
        "SELECT pg_get_expr(r.prqual, r.prrelid) || '|' || (SELECT agginitval FROM pg_aggregate WHERE aggfnoid = 'public.cat(text)'::regprocedure) || '|' || "
        + "(SELECT string_agg(d.dictname, ',') FROM pg_ts_config_map m JOIN pg_ts_dict d ON d.oid = m.mapdict WHERE m.mapcfg = 'public.cfg'::regconfig) "
        + "FROM pg_publication_rel r WHERE r.prrelid = 'public.t'::regclass;";

    [TestMethod]
    [PostgreSqlVersion(Minimum = 15)]
    public async Task ChangesOfCaseInLiteralsAndQuotedNamesAreDeployedAndConverge()
    {
        var databaseName = await CreateDatabaseAsync("g363");
        var projectDirectory = CreateProjectDirectory("g363");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema("status = 'active' AND flag", "a", "public.syn"));

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("((status = 'active'::text) AND flag)|a|syn", await ScalarTextAsync(connectionString, Catalog));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // Keywords and unquoted names in another case are the same definitions.
            WriteSchema(projectDirectory, Schema("STATUS = 'active' and FLAG", "a", "PUBLIC.SYN").Replace("INITCOND", "initcond", StringComparison.Ordinal));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A literal changed only in case, and a name that only quoting sets apart, are changes: publish makes them, and the database converges.
            WriteSchema(projectDirectory, Schema("status = 'Active' AND \"Flag\"", "A", "public.\"Syn\""));
            var changed = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, changed.ExitCode, "publish --execute failed.\n" + changed.Output);
            Assert.AreEqual("((status = 'Active'::text) AND \"Flag\")|A|Syn", await ScalarTextAsync(connectionString, Catalog));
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

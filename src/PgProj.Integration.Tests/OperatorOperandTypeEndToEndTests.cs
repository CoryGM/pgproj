using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-407 against a real server, on every version: a project that defines <c>&lt;</c> for a domain over <c>int8</c>, run by a SQL function that compares two
/// <c>int8</c> values with <c>&lt;</c> (PostgreSQL's own regression tests do this), publishes and converges. Before, the function's <c>&lt;</c> was matched to
/// the project's operator by its symbol alone, and <c>publish</c> and <c>diff</c> failed with a dependency cycle between the two. A <c>CHECK</c> on the
/// domain's values still uses the project's operator, and is still created after it.
/// </summary>
[TestClass]
public sealed class OperatorOperandTypeEndToEndTests
{
    // The CHECK and the view come first in the file, on purpose: the order the objects are written in must not matter.
    private const string Schema = """
        CREATE TABLE public.pair (a int8alias1, b int8alias1, CONSTRAINT pair_ordered CHECK (a < b));
        CREATE VIEW public.pair_base AS SELECT a::int8 < b::int8 AS ordered FROM public.pair;
        CREATE DOMAIN int8alias1 AS int8;
        CREATE FUNCTION f(int8alias1, int8alias1) RETURNS bool LANGUAGE sql IMMUTABLE AS 'select $1::int8 < $2::int8';
        CREATE OPERATOR public.< (PROCEDURE = f, LEFTARG = int8alias1, RIGHTARG = int8alias1);
        """;

    [TestMethod]
    public async Task AFunctionComparingInt8ValuesRunsAnOperatorOnADomainOverInt8AndTheProjectConverges()
    {
        var databaseName = await CreateDatabaseAsync("g407");
        var projectDirectory = CreateProjectDirectory("g407");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);

            // Before, both failed: "A cycle was detected in the dependency graph: public.f(int8alias1,int8alias1) -> public.<(int8alias1,int8alias1) -> ...".
            var planned = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString);
            Assert.DoesNotContain("cycle", planned.Output, planned.Output);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT count(*) FROM pg_operator WHERE oprname = '<' AND oprnamespace = 'public'::regnamespace;"));

            // PostgreSQL resolved the CHECK's < on the domain's values to the project's operator, and the view's < on int8 to the built-in one.
            Assert.AreEqual(
                "pg_constraint",
                await ScalarTextAsync(connectionString, """
                    SELECT string_agg(d.classid::regclass::text, ',' ORDER BY d.classid::regclass::text)
                    FROM pg_depend d JOIN pg_operator o ON o.oid = d.refobjid
                    WHERE d.refclassid = 'pg_operator'::regclass AND o.oprnamespace = 'public'::regnamespace AND d.deptype = 'n';
                    """));
            await ExecuteAsync(connectionString, "INSERT INTO public.pair VALUES (1, 2);");
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, "SELECT ordered::text FROM public.pair_base;"));

            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            // A second publish changes nothing.
            var again = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, again.ExitCode, again.Output);
            Assert.DoesNotContain("CREATE ", again.Output, "A second publish must have nothing to create.\n" + again.Output);
            Assert.DoesNotContain("DROP ", again.Output, "A second publish must have nothing to drop.\n" + again.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

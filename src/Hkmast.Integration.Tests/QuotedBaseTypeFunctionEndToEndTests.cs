using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-483 against a real server: a base type whose support functions are given as quoted strings (<c>INPUT = 'xq4in'</c>) is created after them, reads back
/// with them, and re-diffs empty; the same type written with plain names is no change.
/// </summary>
[TestClass]
public sealed class QuotedBaseTypeFunctionEndToEndTests
{
    private const string Schema = """
        CREATE TYPE public.xq4;
        CREATE FUNCTION public.xq4in(cstring) RETURNS public.xq4 LANGUAGE internal IMMUTABLE STRICT AS $$int4in$$;
        CREATE FUNCTION public.xq4out(public.xq4) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $$int4out$$;
        CREATE TYPE public.xq4 (INTERNALLENGTH = 4, INPUT = 'xq4in', OUTPUT = 'xq4out', ALIGNMENT = int4, PASSEDBYVALUE);
        """;

    [TestMethod]
    public async Task ATypeWithQuotedSupportFunctionsPublishesAndConverges()
    {
        var databaseName = await CreateDatabaseAsync("g483");
        var projectDirectory = CreateProjectDirectory("g483");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-superuser-statements");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual("xq4in xq4out", await ScalarTextAsync(connectionString, "SELECT concat_ws(' ', typinput, typoutput) FROM pg_type WHERE oid = 'public.xq4'::regtype"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Edit(Schema, "INPUT = 'xq4in', OUTPUT = 'xq4out'", "INPUT = public.xq4in, OUTPUT = xq4out"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-496 against a real server: with the search path <c>app, public</c>, each unqualified comment is on the object PostgreSQL itself puts it on when it runs the same
/// statements, in <c>app</c> where both schemas have one and in <c>public</c> otherwise, and the project re-diffs empty.
/// </summary>
[TestClass]
public sealed class SearchPathCommentEndToEndTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TABLE public.t (a int CONSTRAINT k CHECK (a > 0), b int);
        CREATE TABLE app.t (a int CONSTRAINT k CHECK (a > 0), b int);
        CREATE TABLE public.u (a int CONSTRAINT k CHECK (a > 0), b int);
        CREATE TRIGGER g BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();
        CREATE TRIGGER g BEFORE INSERT ON app.t FOR EACH ROW EXECUTE FUNCTION public.f();
        CREATE TRIGGER g BEFORE INSERT ON public.u FOR EACH ROW EXECUTE FUNCTION public.f();
        CREATE POLICY po ON public.t;
        CREATE POLICY po ON app.t;
        CREATE POLICY po ON public.u;
        CREATE COLLATION public.co (LOCALE = 'C');
        CREATE COLLATION app.co (LOCALE = 'C');
        CREATE COLLATION public.co2 (LOCALE = 'C');
        CREATE STATISTICS public.st ON a, b FROM public.t;
        CREATE STATISTICS app.st ON a, b FROM app.t;
        CREATE STATISTICS public.st2 ON a, b FROM public.u;
        CREATE TEXT SEARCH DICTIONARY public.di (TEMPLATE = simple);
        CREATE TEXT SEARCH DICTIONARY app.di (TEMPLATE = simple);
        CREATE TEXT SEARCH DICTIONARY public.di2 (TEMPLATE = simple);
        CREATE TEXT SEARCH CONFIGURATION public.cf (PARSER = default);
        CREATE TEXT SEARCH CONFIGURATION app.cf (PARSER = default);
        CREATE TEXT SEARCH CONFIGURATION public.cf2 (PARSER = default);
        COMMENT ON CONSTRAINT k ON t IS 'k t';
        COMMENT ON CONSTRAINT k ON u IS 'k u';
        COMMENT ON TRIGGER g ON t IS 'g t';
        COMMENT ON TRIGGER g ON u IS 'g u';
        COMMENT ON POLICY po ON t IS 'po t';
        COMMENT ON POLICY po ON u IS 'po u';
        COMMENT ON COLLATION co IS 'co';
        COMMENT ON COLLATION co2 IS 'co2';
        COMMENT ON STATISTICS st IS 'st';
        COMMENT ON STATISTICS st2 IS 'st2';
        COMMENT ON TEXT SEARCH DICTIONARY di IS 'di';
        COMMENT ON TEXT SEARCH DICTIONARY di2 IS 'di2';
        COMMENT ON TEXT SEARCH CONFIGURATION cf IS 'cf';
        COMMENT ON TEXT SEARCH CONFIGURATION cf2 IS 'cf2';
        """;

    // An object's comment beside where it is; the objects PostgreSQL is made with are left out by their numbers.
    private const string Comments = """
        SELECT string_agg(i.type || ' ' || i.identity || '=' || d.description, '|' ORDER BY i.type, i.identity)
        FROM pg_description d CROSS JOIN LATERAL pg_identify_object(d.classoid, d.objoid, d.objsubid) i
        WHERE d.objoid >= 16384;
        """;

    [TestMethod]
    public async Task EachUnqualifiedCommentIsOnTheObjectPostgreSqlPutsItOn()
    {
        var databaseName = await CreateDatabaseAsync("g496");
        var directDatabaseName = await CreateDatabaseAsync("g496d");
        var projectDirectory = CreateProjectDirectory("g496", ", \"searchPath\": [\"app\", \"public\"]");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            var directConnectionString = ConnectionStringFor(directDatabaseName);
            await ExecuteAsync(directConnectionString, "SET search_path = app, public;\n" + Schema);
            var expected = await ScalarTextAsync(directConnectionString, Comments);
            Assert.HasCount(14, expected!.Split('|'), expected);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, Comments));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            await DropDatabaseAsync(directDatabaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

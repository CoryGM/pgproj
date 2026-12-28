using static Hkmast.Integration.Tests.EndToEndSupport;

namespace Hkmast.Integration.Tests;

/// <summary>
/// G-482 against a real server, with the search path <c>app, public</c>: a view's cast type, operators of one name in both schemas, and a PL/pgSQL function with
/// its own search path publish, the server links the operators hkmast links, and the project re-diffs empty.
/// </summary>
[TestClass]
public sealed class SearchPathResolutionEndToEndTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE TYPE public.mood AS ENUM ('a');
        CREATE TYPE app.mood AS ENUM ('a');
        CREATE FUNCTION public.eqf(public.mood, public.mood) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT $1 = $2 $$;
        CREATE FUNCTION app.eqf(app.mood, app.mood) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT $1 = $2 $$;
        CREATE OPERATOR public.=~= (LEFTARG = public.mood, RIGHTARG = public.mood, FUNCTION = public.eqf);
        CREATE OPERATOR app.=~= (LEFTARG = app.mood, RIGHTARG = app.mood, FUNCTION = app.eqf);
        CREATE OPERATOR public.=#= (LEFTARG = public.mood, RIGHTARG = public.mood, FUNCTION = public.eqf);
        CREATE OPERATOR app.=#= (LEFTARG = public.mood, RIGHTARG = public.mood, FUNCTION = public.eqf);
        CREATE TABLE public.t (a public.mood, b public.mood, CONSTRAINT k CHECK (a =~= b), CONSTRAINT k2 CHECK (a =#= b));
        CREATE VIEW public.v AS SELECT 'a'::mood AS m;
        CREATE SEQUENCE app.s;
        CREATE FUNCTION public.f() RETURNS bigint LANGUAGE plpgsql SET search_path = app AS $$ BEGIN RETURN (SELECT last_value FROM s); END $$;
        """;

    [TestMethod]
    public async Task NamesResolvedAlongThePathPublishAndConverge()
    {
        var databaseName = await CreateDatabaseAsync("g482");
        var projectDirectory = CreateProjectDirectory("g482", ", \"searchPath\": [\"app\", \"public\"]");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema);

            var built = await RunAsync("build", "--project", projectFile);
            Assert.AreEqual(0, built.ExitCode, built.Output);
            Assert.DoesNotContain("PlpgsqlBodyReferencePass", built.Output);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            // What the server linked, which is what hkmast now links: k to public's =~=, k2 to app's =#= (the first on the path), the view to app.mood.
            Assert.AreEqual(
                "k:public|k2:app",
                await ScalarTextAsync(connectionString, "SELECT string_agg(c.conname || ':' || o.oprnamespace::regnamespace::text, '|' ORDER BY c.conname) FROM pg_depend d JOIN pg_constraint c ON c.oid = d.objid JOIN pg_operator o ON o.oid = d.refobjid WHERE d.classid = 'pg_constraint'::regclass AND d.refclassid = 'pg_operator'::regclass;"));
            Assert.AreEqual("app.mood", await ScalarTextAsync(connectionString, "SELECT format_type(atttypid, NULL) FROM pg_attribute WHERE attrelid = 'public.v'::regclass AND attname = 'm';"));
            Assert.AreEqual("1", await ScalarTextAsync(connectionString, "SELECT public.f();"));

            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

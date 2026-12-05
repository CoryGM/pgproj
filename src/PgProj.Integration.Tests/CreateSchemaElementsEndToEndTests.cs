using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-360 against a real server. The objects written as elements of <c>CREATE SCHEMA s CREATE TABLE ... CREATE INDEX ... CREATE VIEW ...</c> were put in
/// <c>public</c>, a second element took the first one's DEFAULT, generated expression, index key or trigger <c>WHEN</c>, an index predicate or a view body
/// ran on to the end of the statement, and a trigger was deployed as the whole <c>CREATE SCHEMA</c>. Now each is created in <c>s</c> as written, and
/// converges.
/// </summary>
[TestClass]
public sealed class CreateSchemaElementsEndToEndTests
{
    private const string Sql = """
        CREATE FUNCTION public.touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;

        CREATE SCHEMA s
            CREATE TABLE a (
                id int PRIMARY KEY,
                n text DEFAULT 'a',
                g int GENERATED ALWAYS AS (id * 2) STORED
            )
            CREATE TABLE b (
                id int PRIMARY KEY,
                a_id int REFERENCES a (id),
                n text DEFAULT 'b',
                g int GENERATED ALWAYS AS (id * 3) STORED
            )
            CREATE SEQUENCE q START 5
            CREATE INDEX ia ON a (lower(n)) WHERE id > 1
            CREATE INDEX ib ON b (upper(n)) WHERE id > 2
            CREATE VIEW va AS SELECT id FROM s.a WHERE id > 10
            CREATE VIEW vb AS SELECT id FROM s.b WHERE id > 20
            CREATE TRIGGER t1 BEFORE INSERT ON a FOR EACH ROW WHEN (NEW.id > 1) EXECUTE FUNCTION public.touch()
            CREATE TRIGGER t2 BEFORE INSERT ON b FOR EACH ROW WHEN (NEW.id > 2) EXECUTE FUNCTION public.touch()
            GRANT SELECT ON a TO PUBLIC;
        """;

    [TestMethod]
    public async Task ElementsAreCreatedInTheSchemaAsWritten_AndConverge()
    {
        var databaseName = await CreateDatabaseAsync("g360");
        var projectDirectory = CreateProjectDirectory("g360");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Sql);

            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);

            Assert.AreEqual(
                "a:r b:r ia:i ib:i q:S va:v vb:v",
                await ScalarTextAsync(connectionString, """
                    SELECT string_agg(c.relname || ':' || c.relkind::text, ' ' ORDER BY c.relname COLLATE "C")
                    FROM pg_class c WHERE c.relnamespace = 's'::regnamespace AND c.relkind IN ('r', 'i', 'S', 'v') AND c.relname NOT LIKE '%pkey';
                    """));
            Assert.AreEqual("0", await ScalarTextAsync(connectionString, "SELECT count(*)::text FROM pg_class WHERE relnamespace = 'public'::regnamespace AND relname IN ('a', 'b', 'q', 'va', 'vb');"));
            Assert.AreEqual(
                "s.a.g=(id * 2)|s.a.n='a'::text|s.b.g=(id * 3)|s.b.n='b'::text",
                await ScalarTextAsync(connectionString, """
                    SELECT string_agg(d.adrelid::regclass::text || '.' || a.attname || '=' || pg_get_expr(d.adbin, d.adrelid), '|' ORDER BY d.adrelid::regclass::text COLLATE "C", a.attname COLLATE "C")
                    FROM pg_attrdef d JOIN pg_attribute a ON a.attrelid = d.adrelid AND a.attnum = d.adnum
                    WHERE d.adrelid IN ('s.a'::regclass, 's.b'::regclass);
                    """));
            Assert.AreEqual(
                "CREATE INDEX ia ON s.a USING btree (lower(n)) WHERE (id > 1)|CREATE INDEX ib ON s.b USING btree (upper(n)) WHERE (id > 2)",
                await ScalarTextAsync(connectionString, "SELECT string_agg(pg_get_indexdef(indexrelid), '|' ORDER BY indexrelid::regclass::text COLLATE \"C\") FROM pg_index WHERE indexrelid IN ('s.ia'::regclass, 's.ib'::regclass);"));
            Assert.AreEqual(
                "s.a|s.b",
                await ScalarTextAsync(connectionString, "SELECT string_agg(confrelid::regclass::text || '|' || conrelid::regclass::text, ',') FROM pg_constraint WHERE contype = 'f';"));
            // PostgreSQL 14 and 15 print a one-table view's columns qualified by the table (b.id); 16 and later leave the qualifier off. Either way the view
            // must read s.b with its WHERE, so the text expected is the version's own.
            var qualifier = await ServerMajorAsync() < 16 ? "b." : string.Empty;
            Assert.AreEqual(
                $" SELECT {qualifier}id\n   FROM s.b\n  WHERE ({qualifier}id > 20);",
                await ScalarTextAsync(connectionString, "SELECT pg_get_viewdef('s.vb'::regclass);"));
            Assert.AreEqual(
                "t1:s.a:new.id > 1|t2:s.b:new.id > 2",
                await ScalarTextAsync(connectionString, """
                    SELECT string_agg(tgname || ':' || tgrelid::regclass::text || ':' || substring(pg_get_triggerdef(oid) from 'WHEN \(\((.*)\)\) EXECUTE'), '|' ORDER BY tgname)
                    FROM pg_trigger WHERE NOT tgisinternal;
                    """));
            Assert.AreEqual("true", await ScalarTextAsync(connectionString, "SELECT has_table_privilege('public', 's.a', 'SELECT')::text;"));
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

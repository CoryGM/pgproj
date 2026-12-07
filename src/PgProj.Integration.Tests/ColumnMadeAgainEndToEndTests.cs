using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-439 and G-433 against a real server: a generated column that is dropped and added again keeps its indexes, constraints, statistics, and privileges, in one
/// publish; and a virtual one (PostgreSQL 18) that becomes ordinary keeps its values too.
/// </summary>
[TestClass]
public sealed class ColumnMadeAgainEndToEndTests
{
    private const string Dependents = """
        CREATE INDEX t_ix ON public.t (g, id);
        CREATE INDEX t_partial ON public.t (id) WHERE g > 1;
        CREATE UNIQUE INDEX t_ri ON public.t (g);
        ALTER TABLE public.t REPLICA IDENTITY USING INDEX t_ri;
        COMMENT ON INDEX public.t_ri IS 'the replica identity';
        CREATE STATISTICS public.t_st ON g, n FROM public.t;
        CREATE STATISTICS public.t_sx ON (g + 1) FROM public.t;
        CREATE TABLE public.r (g int, CONSTRAINT r_fk FOREIGN KEY (g) REFERENCES public.t (g));
        CREATE TABLE public.p (id int NOT NULL, n int, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT p_ck CHECK (g > 0)) PARTITION BY LIST (id);
        CREATE INDEX p_ix ON public.p (g);
        CREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);
        CREATE INDEX c_own ON public.c (g, n);
        CREATE TABLE public.o (n int, id int NOT NULL, g int GENERATED ALWAYS AS (n * 2) STORED, CONSTRAINT p_ck CHECK (g > 0), CONSTRAINT o_ck CHECK (g > 1));
        ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (3);
        """;

    private const string Table = "CREATE TABLE public.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) STORED NOT NULL, CONSTRAINT t_ck CHECK (g >= 0), CHECK (g < id + 100), CONSTRAINT t_uq UNIQUE (g));\n";

    [TestMethod]
    [DataRow(false, DisplayName = "grants in the project")]
    [DataRow(true, DisplayName = "grants left out of the project")]
    public async Task AChangedExpressionKeepsWhatUsesTheColumn(bool excludeGrants)
    {
        var grant = excludeGrants ? string.Empty : "GRANT SELECT (g, n) ON public.t TO pg_monitor;\n";
        await PublishOverAsync(excludeGrants, Table + Dependents + grant, (Table + Dependents + grant).Replace("n * 2", "n * 3", StringComparison.Ordinal), async connection =>
        {
            await ExecuteAsync(connection, "INSERT INTO public.t (id, n) VALUES (1, 5); INSERT INTO public.r VALUES (NULL); INSERT INTO public.p (id, n) VALUES (1, 5), (3, 6);");
            if (excludeGrants)
            {
                await ExecuteAsync(connection, "GRANT SELECT (g, n) ON public.t TO pg_monitor;");
            }
        }, async connection =>
        {
            Assert.AreEqual("15", await ScalarTextAsync(connection, "SELECT g::text FROM public.t"));
            Assert.AreEqual("15,18", await ScalarTextAsync(connection, "SELECT string_agg(g::text, ',' ORDER BY id) FROM public.p"));
            Assert.AreEqual("True", await ScalarTextAsync(connection, "SELECT CASE WHEN has_column_privilege('pg_monitor', 'public.t', 'g', 'SELECT') THEN 'True' ELSE 'False' END"));
        });
    }

    [TestMethod]
    public async Task AVirtualColumnMadeOrdinaryKeepsItsValuesAndWhatUsesIt()
    {
        if (await ServerMajorAsync() < 18)
        {
            Assert.Inconclusive("Virtual generated columns need PostgreSQL 18.");
        }

        const string rest = """
            COMMENT ON COLUMN public.t.g IS 'doubled';
            COMMENT ON CONSTRAINT g_nn ON public.t IS 'required';
            GRANT SELECT (g) ON public.t TO pg_monitor;
            CREATE VIEW public.v AS SELECT g FROM public.t;
            CREATE TABLE public.c PARTITION OF public.t FOR VALUES IN (1);
            """;
        await PublishOverAsync(
            excludeGrants: false,
            "CREATE TABLE public.t (id int, n int, g int CONSTRAINT g_nn NOT NULL GENERATED ALWAYS AS (n * 2) VIRTUAL, CONSTRAINT t_ck CHECK (g >= 0)) PARTITION BY LIST (id);\n" + rest,
            "CREATE TABLE public.t (id int, g bigint CONSTRAINT g_nn NOT NULL, CONSTRAINT t_ck CHECK (g >= 0)) PARTITION BY LIST (id);\n" + rest,
            connection => ExecuteAsync(connection, "INSERT INTO public.t (id, n) VALUES (1, 5);"),
            async connection =>
            {
                Assert.AreEqual("10", await ScalarTextAsync(connection, "SELECT g::text FROM public.t"));
                Assert.AreEqual("doubled", await ScalarTextAsync(connection, "SELECT col_description('public.t'::regclass, (SELECT attnum FROM pg_attribute WHERE attrelid = 'public.t'::regclass AND attname = 'g'))"));
            });
    }

    private static async Task PublishOverAsync(bool excludeGrants, string before, string after, Func<string, Task> prepare, Func<string, Task> check)
    {
        var database = await CreateDatabaseAsync("g439");
        var directory = CreateProjectDirectory("g439", excludeGrants ? ", \"excludeGrants\": true" : string.Empty);
        try
        {
            var projectFile = ProjectFile(directory);
            var connection = ConnectionStringFor(database);
            WriteSchema(directory, before);
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute");
            Assert.AreEqual(0, first.ExitCode, "the first publish failed.\n" + first.Output);
            await prepare(connection);

            WriteSchema(directory, after);
            var second = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute", "--allow-destructive");
            Assert.AreEqual(0, second.ExitCode, "the second publish failed.\n" + second.Output);
            await AssertDiffIsEmptyAsync(projectFile, connection);
            await check(connection);
        }
        finally
        {
            await DropDatabaseAsync(database);
            TryDeleteDirectory(directory);
        }
    }
}

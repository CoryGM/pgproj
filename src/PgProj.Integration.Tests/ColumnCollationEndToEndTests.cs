using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-356 against a real server: a column whose collation changes is altered to its type with the new collation, around a view and with an index on it, and
/// a second publish proposes nothing; where before the script had no statement for it and every <c>diff</c> reported it again.
/// </summary>
[TestClass]
public sealed class ColumnCollationEndToEndTests
{
    private const string ColumnCollation = "SELECT coalesce(c.collname, '') FROM pg_attribute a LEFT JOIN pg_collation c ON c.oid = a.attcollation AND a.attcollation <> 100 WHERE a.attrelid = 'public.t'::regclass AND a.attname = 'n'";

    [TestMethod]
    // The collation alone changes, is stated, or is taken away.
    [DataRow("""n text COLLATE "C" """, """n text COLLATE "POSIX" """, "POSIX")]
    [DataRow("n text", """n text COLLATE "C" """, "C")]
    [DataRow("""n text COLLATE "C" """, "n text", "")]
    // The type changes too: the collation the project states is kept, where PostgreSQL would give the new type's default.
    [DataRow("""n varchar(10) COLLATE "C" """, """n varchar(20) COLLATE "C" """, "C")]
    [DataRow("""n varchar(10) COLLATE "C" """, """n text COLLATE "POSIX" """, "POSIX")]
    public async Task TheColumnGetsTheProjectsCollationAndConverges(string database, string project, string collation)
    {
        var databaseName = await CreateDatabaseAsync("g356");
        var projectDirectory = CreateProjectDirectory("g356");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            const string onIt = " CREATE INDEX t_n_idx ON public.t (n); CREATE VIEW public.v AS SELECT t.id, t.n FROM public.t t;\n";
            await ExecuteAsync(connectionString, $"CREATE TABLE public.t (id int PRIMARY KEY, {database});" + onIt + "INSERT INTO public.t VALUES (1, 'b'), (2, 'a');");
            WriteSchema(projectDirectory, $"CREATE TABLE public.t (id int PRIMARY KEY, {project});" + onIt);

            var found = await RunAsync("diff", "--project", projectFile, "--target-connection", connectionString, "--exit-code");
            Assert.AreEqual(2, found.ExitCode, found.Output);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            Assert.AreEqual(collation, await ScalarTextAsync(connectionString, ColumnCollation));
            Assert.AreEqual("2", await ScalarTextAsync(connectionString, "SELECT count(*) FROM public.v"));
            Assert.AreEqual("t_n_idx", await ScalarTextAsync(connectionString, "SELECT indexrelid::regclass::text FROM pg_index WHERE indrelid = 'public.t'::regclass AND NOT indisprimary"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task APartitionedTablesColumnIsChangedOnEveryPartitionAndAPartitionKeyIsRefused()
    {
        var databaseName = await CreateDatabaseAsync("g356p");
        var projectDirectory = CreateProjectDirectory("g356p");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            var partitioned = """
                CREATE TABLE public.p (id int, n text COLLATE {0}, a {1}) PARTITION BY RANGE (id);
                CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);
                CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (10) TO (20);
                CREATE INDEX p_n_idx ON public.p (n);
                CREATE TABLE public.k (n text COLLATE {0}) PARTITION BY LIST (n);

                """;
            // A type change too, which the parent's ALTER carries to the partitions the same way.
            partitioned = partitioned.Replace("{1}", "{2}", StringComparison.Ordinal);
            await ExecuteAsync(connectionString, partitioned.Replace("{0}", "\"C\"", StringComparison.Ordinal).Replace("{2}", "int", StringComparison.Ordinal) + "INSERT INTO public.p VALUES (1, 'a', 1), (11, 'b', 2);");
            partitioned = partitioned.Replace("{2}", "bigint", StringComparison.Ordinal);
            WriteSchema(projectDirectory, partitioned.Replace("{0}", "\"POSIX\"", StringComparison.Ordinal));

            // The partition key's column cannot be altered: publish stops before anything runs, naming it.
            var refused = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(1, refused.ExitCode, refused.Output);
            StringAssert.Contains(refused.Output, "[Table] public.k");

            WriteSchema(projectDirectory, partitioned.Replace("{0}", "\"POSIX\"", StringComparison.Ordinal).Replace("CREATE TABLE public.k (n text COLLATE \"POSIX\")", "CREATE TABLE public.k (n text COLLATE \"C\")", StringComparison.Ordinal));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            Assert.AreEqual(
                "p:POSIX p1:POSIX p2:POSIX",
                await ScalarTextAsync(connectionString, "SELECT string_agg(a.attrelid::regclass::text || ':' || c.collname, ' ' ORDER BY a.attrelid::regclass::text) FROM pg_attribute a JOIN pg_collation c ON c.oid = a.attcollation WHERE a.attrelid IN ('public.p'::regclass, 'public.p1'::regclass, 'public.p2'::regclass) AND a.attname = 'n'"));
            Assert.AreEqual(
                "p:bigint p1:bigint p2:bigint",
                await ScalarTextAsync(connectionString, "SELECT string_agg(a.attrelid::regclass::text || ':' || a.atttypid::regtype::text, ' ' ORDER BY a.attrelid::regclass::text) FROM pg_attribute a WHERE a.attrelid IN ('public.p'::regclass, 'public.p1'::regclass, 'public.p2'::regclass) AND a.attname = 'a'"));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    [TestMethod]
    public async Task ACollationChangeAloneKeepsTheRowsWhereTheyAre()
    {
        // What the lock warning says: the indexes on the column are built again, and the table is not rewritten.
        var databaseName = await CreateDatabaseAsync("g356r");
        var projectDirectory = CreateProjectDirectory("g356r");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            await ExecuteAsync(connectionString, """CREATE TABLE public.t (id int PRIMARY KEY, n text COLLATE "C"); CREATE INDEX t_n_idx ON public.t (n); INSERT INTO public.t VALUES (1, 'b');""");
            WriteSchema(projectDirectory, """CREATE TABLE public.t (id int PRIMARY KEY, n text COLLATE "POSIX"); CREATE INDEX t_n_idx ON public.t (n);""" + "\n");
            const string files = "SELECT pg_relation_filenode('public.t')::text || ' ' || pg_relation_filenode('public.t_n_idx')::text";
            var before = (await ScalarTextAsync(connectionString, files)).Split(' ');

            var plan = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--dry-run");
            StringAssert.Contains(plan.Output, "ALTER COLUMN n TYPE ... COLLATE rebuilds the indexes on the column");
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            var after = (await ScalarTextAsync(connectionString, files)).Split(' ');
            Assert.AreEqual(before[0], after[0], "The table is not rewritten.");
            Assert.AreNotEqual(before[1], after[1], "The index is built again.");
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

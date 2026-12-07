using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-438 against a real server: a partition's or child's own name for a NOT NULL constraint is kept when the column is added to its parent, made NOT NULL there, or added
/// again (PostgreSQL 18 stores the name; older servers take the same script). A rename PostgreSQL cannot make is refused before anything runs.
/// </summary>
[TestClass]
public sealed class NotNullNameBelowEndToEndTests
{
    // o is attached with its own names, m is attached and partitioned itself, with leaf attached under it; c has its parent's names; k is a child that lists the column.
    private const string Schema = """
        CREATE TABLE public.p (id int NOT NULL, n int P) PARTITION BY LIST (id);
        CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL, n int O);
        ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);
        CREATE TABLE public.m (id int CONSTRAINT m_id NOT NULL, n int M) PARTITION BY LIST (id);
        CREATE TABLE public.leaf (id int CONSTRAINT leaf_id NOT NULL, n int L);
        ALTER TABLE public.m ATTACH PARTITION public.leaf FOR VALUES IN (2);
        ALTER TABLE public.p ATTACH PARTITION public.m FOR VALUES IN (2);
        CREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (3);
        CREATE TABLE public.q (id int, n int P);
        CREATE TABLE public.k (n int K) INHERITS (public.q);
        """;

    [TestMethod]
    [DataRow(", w int", ", w int DEFAULT 1 @", DisplayName = "added")]
    [DataRow("", "@", DisplayName = "made NOT NULL")]
    [DataRow(", w int GENERATED ALWAYS AS (id * 2) STORED @", ", w int GENERATED ALWAYS AS (id * 3) STORED @", DisplayName = "added again")]
    public async Task TheNamesBelowAreKept(string before, string after)
    {
        // "added" starts without the column.
        var start = before == ", w int" ? string.Empty : before;
        var (first, second) = (Build(start, "p_x"), Build(after, "p_x"));
        await RunInDatabaseAsync(async (projectFile, connection, write) =>
        {
            write(first);
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute");
            Assert.AreEqual(0, published.ExitCode, "the first publish failed.\n" + published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connection);
            await ExecuteAsync(connection, "INSERT INTO public.p (id, n) VALUES (1, 1), (2, 2), (3, 3); INSERT INTO public.k (id, n) VALUES (1, 1);");

            write(second);
            published = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, "the second publish failed.\n" + published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connection);
            if (await ServerMajorAsync() >= 18)
            {
                Assert.AreEqual("c=p_x k=k_x leaf=leaf_x m=m_x o=o_x p=p_x q=p_x", await ScalarTextAsync(connection,
                    "SELECT string_agg(conrelid::regclass || '=' || conname, ' ' ORDER BY conrelid::regclass::text) FROM pg_constraint WHERE contype = 'n' AND conname LIKE '%\\_x'"), published.Output);
            }
        });
    }

    [TestMethod]
    [DataRow("", DisplayName = "the name left out")]
    [DataRow("CONSTRAINT o_w ", DisplayName = "the partition's own name")]
    public async Task AnIdentityColumnIsAddedAboveAPartition(string name)
    {
        if (await ServerMajorAsync() < 17)
        {
            Assert.Inconclusive("PostgreSQL 17 is the first that adds an identity column to a table with partitions.");
        }

        static string Schema(string parent, string partition)
            => $"CREATE TABLE public.p (id int NOT NULL{parent}) PARTITION BY LIST (id); CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL{partition}); ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);";
        await RunInDatabaseAsync(async (projectFile, connection, write) =>
        {
            write(Schema(string.Empty, string.Empty));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await ExecuteAsync(connection, "INSERT INTO public.p (id) VALUES (1), (1);");

            write(Schema(", \"W w\" int GENERATED ALWAYS AS IDENTITY (START WITH 10 INCREMENT BY 5)", $", \"W w\" int {name}NOT NULL"));
            published = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute", "--allow-destructive");
            Assert.AreEqual(0, published.ExitCode, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connection);
            await ExecuteAsync(connection, "INSERT INTO public.p (id) VALUES (1);");
            Assert.AreEqual("10 15 20", await ScalarTextAsync(connection, "SELECT string_agg(\"W w\"::text, ' ' ORDER BY \"W w\") FROM public.p"), published.Output);
        });
    }

    [TestMethod]
    [DataRow("", " GENERATED ALWAYS AS IDENTITY", DisplayName = "made an identity")]
    [DataRow(" GENERATED ALWAYS AS IDENTITY", "", DisplayName = "no longer an identity")]
    [DataRow(" GENERATED ALWAYS AS IDENTITY", " GENERATED BY DEFAULT AS IDENTITY", DisplayName = "another kind of identity")]
    public async Task APartitionedTablesIdentityIsChangedOnItAlone(string before, string after)
        => await RunInDatabaseAsync(async (projectFile, connection, write) =>
        {
            foreach (var identity in new[] { before, after })
            {
                write($"CREATE TABLE public.p (id int NOT NULL, w int NOT NULL{identity}) PARTITION BY LIST (id); CREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1); "
                    + "CREATE TABLE public.o (id int NOT NULL, w int NOT NULL); ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (2);");
                var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute", "--allow-destructive");
                Assert.AreEqual(0, published.ExitCode, published.Output);
                await AssertDiffIsEmptyAsync(projectFile, connection);
            }
        });

    [TestMethod]
    [DataRow("o_x", "o_y", DisplayName = "a partition's")]
    [DataRow("p_x", "p_y", DisplayName = "the parent's, with a partition's own name below")]
    public async Task ARenamePostgreSqlCannotMakeIsRefused(string oldName, string newName)
    {
        if (await ServerMajorAsync() < 18)
        {
            Assert.Inconclusive("NOT NULL constraint names need PostgreSQL 18.");
        }

        await RunInDatabaseAsync(async (projectFile, connection, write) =>
        {
            write(Build("@", "p_x"));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute");
            Assert.AreEqual(0, published.ExitCode, published.Output);

            write(Build("@", "p_x").Replace(oldName, newName, StringComparison.Ordinal));
            published = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute");
            Assert.AreNotEqual(0, published.ExitCode, published.Output);
            Assert.Contains("TODO/unsupported placeholder", published.Output);
        });
    }

    /// <summary>The schema with <paramref name="rest"/> after each table's n, its <c>@</c> that table's named NOT NULL.</summary>
    private static string Build(string rest, string parentName)
    {
        var sql = Schema;
        foreach (var (mark, name) in new[] { ("n int P", parentName), ("n int O", "o_x"), ("n int M", "m_x"), ("n int L", "leaf_x"), ("n int K", "k_x") })
        {
            // k has id from q, so its generated column is the parent's.
            var own = mark == "n int K" && rest.Contains("GENERATED", StringComparison.Ordinal) ? ", w int @" : rest;
            sql = sql.Replace(mark, "n int " + own.Replace("@", $"CONSTRAINT {name} NOT NULL", StringComparison.Ordinal), StringComparison.Ordinal);
        }

        return sql;
    }

    private static async Task RunInDatabaseAsync(Func<string, string, Action<string>, Task> test)
    {
        var database = await CreateDatabaseAsync("g438");
        var directory = CreateProjectDirectory("g438");
        try
        {
            await test(ProjectFile(directory), ConnectionStringFor(database), sql => WriteSchema(directory, sql));
        }
        finally
        {
            await DropDatabaseAsync(database);
            TryDeleteDirectory(directory);
        }
    }
}

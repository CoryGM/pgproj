using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-432 against a real server: PostgreSQL carries a parent's <c>SET DEFAULT</c> and <c>DROP DEFAULT</c> down to its partitions and children, also to one whose
/// default is its own, which <c>diff</c> then reported. Such a child now keeps its default, and one that takes its parent's, in the project or not, still does.
/// </summary>
[TestClass]
public sealed class ChildDefaultEndToEndTests
{
    // own_none is attached with its columns in another order, so it is a table of its own, with no default; own_three and kid state theirs; same takes the parent's.
    private const string Schema = """
        CREATE TABLE public.p (id int NOT NULL, v TYPE PARENT) PARTITION BY LIST (id);
        CREATE TABLE public.own_none (v TYPE, id int NOT NULL);
        ALTER TABLE public.p ATTACH PARTITION public.own_none FOR VALUES IN (1);
        CREATE TABLE public.own_three PARTITION OF public.p FOR VALUES IN (2);
        ALTER TABLE ONLY public.own_three ALTER COLUMN v SET DEFAULT 3;
        CREATE TABLE public.same PARTITION OF public.p FOR VALUES IN (3);
        CREATE TABLE public.q (id int, v TYPE PARENT);
        CREATE TABLE public.kid () INHERITS (public.q);
        ALTER TABLE ONLY public.kid ALTER COLUMN v SET DEFAULT 4;
        CREATE TABLE public.heir () INHERITS (public.q);
        """;

    private const string Defaults = """
        SELECT string_agg(c.relname || '=' || coalesce(pg_get_expr(d.adbin, d.adrelid), '-'), ' ' ORDER BY c.relname)
        FROM pg_class c JOIN pg_attribute a ON a.attrelid = c.oid AND a.attname = 'v' LEFT JOIN pg_attrdef d ON d.adrelid = c.oid AND d.adnum = a.attnum
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r', 'p')
        """;

    [TestMethod]
    [DataRow("int", "", "int", "DEFAULT 5", "5", DisplayName = "added")]
    [DataRow("int", "DEFAULT 5", "int", "DEFAULT 6", "6", DisplayName = "changed")]
    [DataRow("int", "DEFAULT 5", "int", "", "-", DisplayName = "dropped")]
    [DataRow("int", "DEFAULT 5", "bigint", "DEFAULT 5", "5", DisplayName = "set again around a type change")]
    [DataRow("int", "", "bigint", "", "-", DisplayName = "a type change, the parent with none (G-435)")]
    [DataRow("int", "", "bigint", "DEFAULT 5", "5", DisplayName = "added with a type change (G-435)")]
    public async Task AChildKeepsItsOwnDefaultWhenItsParentsChanges(string oldType, string before, string newType, string after, string parent)
    {
        var databaseName = await CreateDatabaseAsync("g432");
        var projectDirectory = CreateProjectDirectory("g432");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, Schema.Replace("TYPE", oldType, StringComparison.Ordinal).Replace("PARENT", before, StringComparison.Ordinal));
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, first.ExitCode, "publish --execute failed.\n" + first.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);

            WriteSchema(projectDirectory, Schema.Replace("TYPE", newType, StringComparison.Ordinal).Replace("PARENT", after, StringComparison.Ordinal));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            var defaults = (await ScalarTextAsync(connectionString, Defaults))?.Replace("'3'::bigint", "3", StringComparison.Ordinal).Replace("'4'::bigint", "4", StringComparison.Ordinal);
            Assert.AreEqual($"heir={parent} kid=4 own_none=- own_three=3 p={parent} q={parent} same={parent}", defaults, published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    /// <summary>G-435: PostgreSQL has no cast for a <c>text</c> default to an enum, so a child's own is set aside while its parent's column changes type.</summary>
    [TestMethod]
    public async Task AChildsOwnDefaultWithNoCastToTheNewTypeIsSetAgain()
    {
        const string schema = """
            CREATE TYPE public.mood AS ENUM ('a', 'b');
            CREATE TABLE public.q (id int, v TYPE);
            CREATE TABLE public.kid () INHERITS (public.q);
            ALTER TABLE ONLY public.kid ALTER COLUMN v SET DEFAULT 'a';
            CREATE TABLE public.p (id int NOT NULL, v TYPE) PARTITION BY LIST (id);
            CREATE TABLE public.part PARTITION OF public.p FOR VALUES IN (2);
            ALTER TABLE ONLY public.part ALTER COLUMN v SET DEFAULT 'b';
            """;
        var databaseName = await CreateDatabaseAsync("g435");
        var projectDirectory = CreateProjectDirectory("g435");
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, schema.Replace("v TYPE", "v text", StringComparison.Ordinal));
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, first.ExitCode, "publish --execute failed.\n" + first.Output);

            WriteSchema(projectDirectory, schema.Replace("v TYPE", "v public.mood", StringComparison.Ordinal));
            var published = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");

            Assert.AreEqual(0, published.ExitCode, "publish --execute failed.\n" + published.Output);
            Assert.AreEqual("kid='a'::mood p=- part='b'::mood q=-", await ScalarTextAsync(connectionString, Defaults), published.Output);
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }
}

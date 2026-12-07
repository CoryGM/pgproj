using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// A change to a column of an <c>INHERITS</c> parent, against a real server with rows. G-441: PostgreSQL carries it to the children, and refuses it again there. G-440: a
/// column that becomes the child's own keeps its values. <c>k</c> inherits from <c>p</c>, and <c>g</c> from <c>k</c>.
/// </summary>
[TestClass]
public sealed class InheritedColumnEndToEndTests
{
    private const string Grandchild = " CREATE TABLE public.g (y int) INHERITS (public.k);";
    private const string Plain = "CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p);" + Grandchild;
    private const string TwoParents = "CREATE TABLE public.p (id int, v int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q);" + Grandchild;
    private const string Listed = "CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (v int, z int) INHERITS (public.p);" + Grandchild;

    [TestMethod]
    [DataRow(Plain, "CREATE TABLE public.p (id int,\n-- @renamed-from: v\nw int); CREATE TABLE public.k (z int) INHERITS (public.p);" + Grandchild, "w", "5", DisplayName = "renamed")]
    [DataRow(Plain + " ALTER TABLE ONLY public.k ALTER COLUMN v SET DEFAULT 4;",
        "CREATE TABLE public.p (id int,\n-- @renamed-from: v\nw int); CREATE TABLE public.k (z int) INHERITS (public.p);" + Grandchild + " ALTER TABLE ONLY public.k ALTER COLUMN w SET DEFAULT 4;",
        "w", "5", DisplayName = "renamed, the child with its own default")]
    [DataRow(Listed, "CREATE TABLE public.p (id int,\n-- @renamed-from: v\nw int); CREATE TABLE public.k (w int, z int) INHERITS (public.p);" + Grandchild, "w", "5", DisplayName = "renamed, the child lists it")]
    [DataRow(Plain, "CREATE TABLE public.p (id int, v int, w int DEFAULT 1); CREATE TABLE public.k (z int) INHERITS (public.p);" + Grandchild + " ALTER TABLE ONLY public.k ALTER COLUMN w SET DEFAULT 4;",
        "w", "1", DisplayName = "added, the child with its own default")]
    [DataRow(Plain, "CREATE TABLE public.p (id int, v int, w int DEFAULT 1); CREATE TABLE public.k (w int DEFAULT 4 CONSTRAINT k_nn NOT NULL, z int) INHERITS (public.p); COMMENT ON COLUMN public.k.w IS 'mine';" + Grandchild,
        "w", "4", DisplayName = "added, the child lists it")]
    [DataRow("CREATE TABLE public.p (id int, v int, CONSTRAINT ck CHECK (v > 0)); CREATE TABLE public.k (v int, z int, CONSTRAINT ck CHECK (v > 0)) INHERITS (public.p);" + Grandchild,
        "CREATE TABLE public.p (id int, v numeric, CONSTRAINT ck CHECK (v > 0)); CREATE TABLE public.k (v numeric, z int, CONSTRAINT ck CHECK (v > 0)) INHERITS (public.p);" + Grandchild,
        "v", "5", DisplayName = "retyped, the child lists it and the CHECK")]
    [DataRow("CREATE TABLE public.p (id int, v int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p);" + Grandchild,
        "CREATE TABLE public.p (id int, v int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p);" + Grandchild,
        "x", "6", DisplayName = "regenerated, the child lists it")]
    [DataRow(Plain, "CREATE TABLE public.p (id int, v int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p); COMMENT ON COLUMN public.k.x IS 'mine';" + Grandchild,
        "x", "6", DisplayName = "added as a generated column, the child lists it")]
    [DataRow("CREATE TABLE public.p (id int, v int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p);" + Grandchild,
        "CREATE TABLE public.p (id int, v int, x int); CREATE TABLE public.k (x int, z int) INHERITS (public.p);" + Grandchild,
        "x", "4", DisplayName = "made ordinary, the child lists it")]
    [DataRow(Plain, "CREATE TABLE public.p (id int); CREATE TABLE public.k (v int, z int) INHERITS (public.p);" + Grandchild, "v", "5", DisplayName = "moved to the child (G-440)")]
    [DataRow(Plain, "CREATE TABLE public.p (id int); CREATE TABLE public.k (\n-- @renamed-from: v\nw bigint, z int) INHERITS (public.p);" + Grandchild, "w", "5", DisplayName = "moved to the child, renamed and retyped (G-440)")]
    [DataRow(Plain, "CREATE TABLE public.p (id int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (v int, y int) INHERITS (public.k);", "v", "5", DisplayName = "moved to the grandchild (G-440)")]
    [DataRow(Plain, "CREATE TABLE public.p (id int); CREATE TABLE public.k (id int, v int, z int);" + Grandchild, "v", "5", DisplayName = "dropped from the parent as the child leaves it (G-440)")]
    [DataRow(Plain + " CREATE TABLE public.z (u int) INHERITS (public.p);", "CREATE TABLE public.p (id int); CREATE TABLE public.k (z int, v int) INHERITS (public.p);" + Grandchild + " CREATE TABLE public.z (id int, v int, u int);",
        "v", "5", DisplayName = "moved to one child as another leaves (G-440)")]
    [DataRow(Plain + " CREATE TABLE public.a (u int) INHERITS (public.p);", "CREATE TABLE public.p (id int); CREATE TABLE public.k (z int, v int) INHERITS (public.p);" + Grandchild + " CREATE TABLE public.a (u int) INHERITS (public.p);",
        "v", "5", DisplayName = "moved to one child and dropped from another (G-440)")]
    [DataRow(TwoParents, "CREATE TABLE public.p (id int); CREATE TABLE public.q (id int); CREATE TABLE public.k (v int, z int) INHERITS (public.p, public.q);" + Grandchild, "v", "5", DisplayName = "moved from two parents to the child (G-440)")]
    [DataRow(TwoParents, "CREATE TABLE public.p (id int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q);" + Grandchild, "v", "5", DisplayName = "dropped from one of two parents (G-440)")]
    [DataRow(TwoParents + " CREATE TABLE public.s () INHERITS (public.p);", "CREATE TABLE public.p (id int); CREATE TABLE public.q (id int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q);" + Grandchild + " CREATE TABLE public.s (v int) INHERITS (public.p);",
        "id", "2", DisplayName = "dropped from two parents, moved to another child of one (G-440)")]
    [DataRow(TwoParents, "CREATE TABLE public.p (id int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p);" + Grandchild, "id", "2", DisplayName = "dropped from one parent as the child leaves the other (G-440)")]
    public async Task AParentsColumnChangesOnceAndTheRowsKeepTheirValues(string before, string after, string column, string value)
    {
        var database = await CreateDatabaseAsync("g441");
        var directory = CreateProjectDirectory("g441");
        try
        {
            var (projectFile, connection) = (ProjectFile(directory), ConnectionStringFor(database));
            WriteSchema(directory, before);
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute");
            Assert.AreEqual(0, first.ExitCode, "the first publish failed.\n" + first.Output);
            await AssertDiffIsEmptyAsync(projectFile, connection);
            await ExecuteAsync(connection, "INSERT INTO public.g (id, v) VALUES (2, 5);");

            WriteSchema(directory, after);
            var second = await RunAsync("publish", "--project", projectFile, "--target-connection", connection, "--execute", "--allow-destructive");
            Assert.AreEqual(0, second.ExitCode, "the second publish failed.\n" + second.Output);
            await AssertDiffIsEmptyAsync(projectFile, connection);
            Assert.AreEqual(value, await ScalarTextAsync(connection, $"SELECT {column}::text FROM public.g"), second.Output);
        }
        finally
        {
            await DropDatabaseAsync(database);
            TryDeleteDirectory(directory);
        }
    }
}

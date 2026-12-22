using static PgProj.Integration.Tests.EndToEndSupport;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-461 against a real server (approved 2026-12-22). A column moved between two composite types whose fields are reordered had a nested value read through
/// text, by position, below a depth of 16 and in a field whose type's name ends in brackets (<c>"p[1]"</c>), so its fields were swapped with no sign; a type
/// named <c>"p]"</c> was refused as an array. Each level is now rebuilt by field name.
/// </summary>
[TestClass]
public sealed class CompositeMoveDepthAndNameEndToEndTests
{
    private const int Depth = 18;

    [TestMethod]
    public async Task AValueNestedEighteenLevelsDeepKeepsItsFieldsByName()
    {
        var path = "(c)";
        for (var level = 0; level < Depth - 1; level++)
        {
            path = $"({path}.n)";
        }

        await MoveAndCheckAsync(
            "g461d",
            Chain("a", "x int, y int") + "CREATE TABLE public.t (id int PRIMARY KEY, c public.a0);\n",
            $"INSERT INTO public.t VALUES (1, {Value("a", 0)});",
            Chain("a", "x int, y int") + Chain("b", "y int, x int") + "CREATE TABLE public.t (id int PRIMARY KEY, c public.b0);\n",
            $"SELECT {path}.x || '|' || {path}.y FROM public.t",
            "100|200");
    }

    [TestMethod]
    [DataRow("p[1]", "q[1]")]
    [DataRow("p]", "q]")]
    public async Task AFieldWhoseTypeNameEndsInABracketKeepsItsFieldsByName(string oldName, string newName)
    {
        var types = $"""
            CREATE TYPE public."{oldName}" AS (x int, y int);
            CREATE TYPE public."{newName}" AS (y int, x int);
            CREATE TYPE public.o AS (f public."{oldName}");
            CREATE TYPE public.n AS (f public."{newName}");

            """;

        await MoveAndCheckAsync(
            "g461b",
            types + "CREATE TABLE public.t (id int PRIMARY KEY, c public.o);\n",
            $"INSERT INTO public.t VALUES (1, ROW(ROW(1, 2)::public.\"{oldName}\")::public.o);",
            types + "CREATE TABLE public.t (id int PRIMARY KEY, c public.n);\n",
            "SELECT ((c).f).x || '|' || ((c).f).y FROM public.t",
            "1|2");
    }

    private static async Task MoveAndCheckAsync(string name, string before, string data, string after, string query, string expected)
    {
        var databaseName = await CreateDatabaseAsync(name);
        var projectDirectory = CreateProjectDirectory(name);
        try
        {
            var connectionString = ConnectionStringFor(databaseName);
            var projectFile = ProjectFile(projectDirectory);
            WriteSchema(projectDirectory, before);
            var first = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute");
            Assert.AreEqual(0, first.ExitCode, first.Output);
            await ExecuteAsync(connectionString, data);

            WriteSchema(projectDirectory, after);
            var moved = await RunAsync("publish", "--project", projectFile, "--target-connection", connectionString, "--execute", "--allow-destructive");
            Assert.AreEqual(0, moved.ExitCode, moved.Output);
            Assert.AreEqual(expected, await ScalarTextAsync(connectionString, query));
            await AssertDiffIsEmptyAsync(projectFile, connectionString);
        }
        finally
        {
            await DropDatabaseAsync(databaseName);
            TryDeleteDirectory(projectDirectory);
        }
    }

    /// <summary>A chain of <see cref="Depth"/> composite types, <c>{prefix}0</c> to <c>{prefix}17</c>, each holding the next in a field <c>n</c>.</summary>
    private static string Chain(string prefix, string deepestFields)
    {
        var sql = $"CREATE TYPE public.{prefix}{Depth - 1} AS ({deepestFields});\n";
        for (var level = Depth - 2; level >= 0; level--)
        {
            sql += $"CREATE TYPE public.{prefix}{level} AS (x int, n public.{prefix}{level + 1});\n";
        }

        return sql;
    }

    /// <summary>A value of <c>{prefix}{level}</c> whose deepest level holds <c>x = 100, y = 200</c>.</summary>
    private static string Value(string prefix, int level)
        => level == Depth - 1
            ? $"ROW(100, 200)::public.{prefix}{level}"
            : $"ROW({level}, {Value(prefix, level + 1)})::public.{prefix}{level}";
}

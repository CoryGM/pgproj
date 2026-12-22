using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-461: a column moved between two composite types is rebuilt by field name at every level. Below a depth of 16 a nested value was read through text, by
/// position, so reordered fields there were swapped; and whether a field was an array was read from the end of its type's name, so a type named
/// <c>"p[1]"</c> was taken for an array of <c>p</c> (and read by position) and one named <c>"p]"</c> was refused as an array.
/// </summary>
[TestClass]
public sealed class CompositeMoveDepthAndNameDeployTests
{
    private const int Depth = 18;

    [TestMethod]
    public void AValueNestedMoreThanSixteenLevelsDeepIsRebuiltByNameAtTheDeepestLevel()
    {
        var script = Script(Chain("a", "x int, y int"), Chain("b", "y int, x int"), "public.a0", "public.b0");

        StringAssert.Contains(script, "::text::\"public\".\"b17\"", script);
        Assert.DoesNotContain("TODO", script, script);
    }

    [TestMethod]
    public void AFieldOfACompositeTypeWhoseNameEndsInBracketsIsRebuiltByName()
    {
        const string types = "CREATE TYPE public.\"p[1]\" AS (x int, y int); CREATE TYPE public.\"q[1]\" AS (y int, x int); "
            + "CREATE TYPE public.o AS (f public.\"p[1]\"); CREATE TYPE public.n AS (f public.\"q[1]\"); ";

        var script = Script(types, types, "public.o", "public.n");

        StringAssert.Contains(script, "::text::\"public\".\"q[1]\"", script);
        Assert.DoesNotContain("TODO", script, script);
    }

    [TestMethod]
    public void AFieldOfACompositeTypeWhoseNameEndsInABracketIsNotTakenForAnArray()
    {
        const string types = "CREATE TYPE public.\"p]\" AS (x int, y int); CREATE TYPE public.\"q]\" AS (y int, x int); "
            + "CREATE TYPE public.o AS (f public.\"p]\"); CREATE TYPE public.n AS (f public.\"q]\"); ";

        var script = Script(types, types, "public.o", "public.n");

        Assert.DoesNotContain("is an array", script, script);
        StringAssert.Contains(script, "::text::\"public\".\"q]\"", script);
    }

    [TestMethod]
    public void AnArrayOfACompositeTypeWhoseNameEndsInBracketsIsStillAnArray()
    {
        const string types = "CREATE TYPE public.\"p[1]\" AS (x int, y int); CREATE TYPE public.\"q[1]\" AS (y int, x int); "
            + "CREATE TYPE public.o AS (f public.\"p[1]\"[]); CREATE TYPE public.n AS (f public.\"q[1]\"[]); ";

        var script = Script(types, types, "public.o", "public.n");

        StringAssert.Contains(script, "its field \"f\" is an array of the composite type", script);
    }

    [TestMethod]
    public void TypesThatContainThemselvesNeverReachTheRebuild()
    {
        // PostgreSQL refuses such types, and so does the dependency graph, before a rebuild by name could go round them without end.
        const string types = "CREATE TYPE public.oa AS (f public.ob); CREATE TYPE public.ob AS (f public.oa, z int); "
            + "CREATE TYPE public.na AS (f public.nb); CREATE TYPE public.nb AS (z int, f public.na); ";

        Assert.ThrowsExactly<GraphCycleException>(() => Script(types, types, "public.oa", "public.na"));
    }

    /// <summary>A chain of <see cref="Depth"/> composite types, <c>{prefix}0</c> to <c>{prefix}17</c>, each holding the next in a field <c>n</c>.</summary>
    private static string Chain(string prefix, string deepestFields)
    {
        var sql = $"CREATE TYPE public.{prefix}{Depth - 1} AS ({deepestFields}); ";
        for (var level = Depth - 2; level >= 0; level--)
        {
            sql += $"CREATE TYPE public.{prefix}{level} AS (x int, n public.{prefix}{level + 1}); ";
        }

        return sql;
    }

    private static string Script(string oldTypes, string newTypes, string oldColumn, string newColumn)
    {
        var oldModel = Build(oldTypes + (oldTypes == newTypes ? string.Empty : newTypes) + $"CREATE TABLE public.t (c {oldColumn});");
        var newModel = Build(oldTypes + (oldTypes == newTypes ? string.Empty : newTypes) + $"CREATE TABLE public.t (c {newColumn});");
        return new ScriptGenerator().GenerateSqlScript(new ScriptGenerator().Generate(
            new DiffEngine().Diff(oldModel, newModel),
            new DependencyAnalyzer().Analyze(oldModel, newModel)));
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

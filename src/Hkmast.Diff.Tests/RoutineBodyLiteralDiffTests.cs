using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-480: a routine's body compares with the white space of its string constants kept, as PostgreSQL keeps it. With no server rendering of the body to go
/// by, <c>'A  B'</c> changed to <c>'A B'</c> was no change, because the body's comparison form made every run of white space one space, inside a constant too.
/// White space outside the constants is still no change.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RoutineBodyLiteralDiffTests
{
    [TestMethod]
    [DataRow("LANGUAGE sql AS $$ SELECT 'A  B' $$", "LANGUAGE sql AS $$ SELECT 'A B' $$", DisplayName = "sql")]
    [DataRow("LANGUAGE plpgsql AS $$ BEGIN RETURN 'A  B'; END $$", "LANGUAGE plpgsql AS $$ BEGIN RETURN 'A B'; END $$", DisplayName = "plpgsql")]
    [DataRow("LANGUAGE plpgsql AS $$ BEGIN RETURN 'it''s  so'; END $$", "LANGUAGE plpgsql AS $$ BEGIN RETURN 'it''s so'; END $$", DisplayName = "a doubled quote before the spaces")]
    public void WhiteSpaceInsideAConstantIsAChange(string before, string after)
    {
        var result = new DiffEngine().Execute(Build(Function(before)), Build(Function(after)));

        Assert.HasCount(1, result.ModifiedFunctions, Describe(result));
    }

    [TestMethod]
    [DataRow("LANGUAGE plpgsql AS $$ BEGIN RETURN 'A  B'; END $$", "LANGUAGE plpgsql AS $$ BEGIN\n    RETURN   'A  B';\nEND $$", DisplayName = "plpgsql")]
    [DataRow("LANGUAGE sql AS $$ SELECT 'A  B' $$", "LANGUAGE sql AS $$   SELECT    'A  B'   $$", DisplayName = "sql")]
    public void WhiteSpaceOutsideTheConstantsIsNoChange(string before, string after)
    {
        var result = new DiffEngine().Execute(Build(Function(before)), Build(Function(after)));

        Assert.IsEmpty(result.ModifiedFunctions, Describe(result));
    }

    [TestMethod]
    public void AProceduresConstantIsComparedTheSameWay()
    {
        var result = new DiffEngine().Execute(
            Build("CREATE PROCEDURE public.p() LANGUAGE plpgsql AS $$ BEGIN RAISE NOTICE 'A  B'; END $$;"),
            Build("CREATE PROCEDURE public.p() LANGUAGE plpgsql AS $$ BEGIN RAISE NOTICE 'A B'; END $$;"));

        Assert.HasCount(1, result.ModifiedProcedures);
    }

    private static string Function(string tail) => $"CREATE FUNCTION public.f() RETURNS text {tail};";

    private static string Describe(DiffResult result)
        => string.Join(Environment.NewLine, result.ModifiedFunctions.Select(static change => change.NodeId + ": " + string.Join("; ", change.Details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}"))));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

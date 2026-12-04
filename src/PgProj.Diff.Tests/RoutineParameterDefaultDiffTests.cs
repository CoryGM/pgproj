using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-387: a routine's parameter defaults are compared as PostgreSQL renders them when both sides have the renderings, so the casts and parentheses the server
/// adds are no change and another default still is; without renderings on both sides, the canonical forms decide as before.
/// </summary>
[TestClass]
public sealed class RoutineParameterDefaultDiffTests
{
    [TestMethod]
    public void TheRenderingsDecideWhenBothSidesHaveThem()
    {
        var live = Rendered(Function("to_tsvector('app.cfg'::regconfig, 'a'::text)"), "to_tsvector('app.cfg'::regconfig, 'a'::text)");
        var project = Rendered(Function("to_tsvector('app.cfg', 'a')"), "to_tsvector('app.cfg'::regconfig, 'a'::text)");
        Assert.IsEmpty(new DiffEngine().Diff(live, project).Modified);
        Assert.IsEmpty(new DiffEngine().Diff(project, live).Modified);

        var other = Rendered(Function("to_tsvector('app.cfg', 'b')"), "to_tsvector('app.cfg'::regconfig, 'b'::text)");
        AssertParametersChanged(new DiffEngine().Diff(live, other));
        AssertParametersChanged(new DiffEngine().Diff(other, live));

        var none = Rendered(Function(null), null);
        AssertParametersChanged(new DiffEngine().Diff(live, none));
        AssertParametersChanged(new DiffEngine().Diff(none, live));
    }

    [TestMethod]
    public void WithoutRenderingsOnBothSidesTheCanonicalFormsDecide()
    {
        // The fallback's known limit: a cast the server adds inside a call is kept, so this reads as changed until it can be rendered.
        var live = Rendered(Function("to_tsvector('app.cfg'::regconfig, 'a'::text)"), "to_tsvector('app.cfg'::regconfig, 'a'::text)");
        AssertParametersChanged(new DiffEngine().Diff(live, Function("to_tsvector('app.cfg', 'a')")));

        // What the canonical form does fold still converges, and a real change is still a change.
        Assert.IsEmpty(new DiffEngine().Diff(Function("'x'::text"), Function("'x'")).Modified);
        AssertParametersChanged(new DiffEngine().Diff(Function("'x'::text"), Function("'y'")));
    }

    [TestMethod]
    public void TheRenderingStandsForTheDefaultOnlyAndANameIsStillCompared()
    {
        var live = Rendered(Function("to_tsvector('app.cfg'::regconfig, 'a'::text)"), "to_tsvector('app.cfg'::regconfig, 'a'::text)");
        var renamed = Rendered(Function("to_tsvector('app.cfg', 'a')", parameterName: "w"), "to_tsvector('app.cfg'::regconfig, 'a'::text)");

        AssertParametersChanged(new DiffEngine().Diff(live, renamed));
    }

    private static void AssertParametersChanged(ChangeSet diff)
        => Assert.IsTrue(
            diff.Modified.Single().Details.Any(static detail => detail.PropertyName == "Signature.Parameters"),
            string.Join(", ", diff.Modified.SelectMany(static change => change.Details).Select(static detail => detail.PropertyName)));

    private static DatabaseModel Function(string? defaultExpression, string parameterName = "v")
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(
            $"CREATE SCHEMA app; CREATE FUNCTION app.f({parameterName} tsvector{(defaultExpression is null ? string.Empty : " DEFAULT " + defaultExpression)}) RETURNS int LANGUAGE sql AS 'SELECT 1';")]);

    private static DatabaseModel Rendered(DatabaseModel model, string? rendering)
    {
        model.Functions = model.Functions.ToDictionary(
            static entry => entry.Key,
            entry => entry.Value with
            {
                Signature = entry.Value.Signature! with
                {
                    Parameters = [.. entry.Value.Signature.Parameters.Select(parameter => parameter with { ServerRenderedDefault = rendering })],
                    HasServerRenderedDefaults = true,
                },
            },
            SqlIdentifiers.NameComparer);
        return model;
    }
}

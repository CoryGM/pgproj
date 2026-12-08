using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>G-446: PostgreSQL's renderings of a <c>CHECK</c> that differ only in how <c>AND</c>s or <c>OR</c>s nest are no change; any other difference is.</summary>
[TestClass]
[DoNotParallelize]
public sealed class BooleanNestingDiffTests
{
    private const string Nested = "((a > 0) AND ((a >= 1) AND (a <= 8)) AND (a < 9))";

    [TestMethod]
    [DataRow(Nested)]
    [DataRow("((a > 0) AND (a >= 1) AND (a <= 8) AND (a < 9))")]
    public void NestingAloneIsNoChange(string project)
    {
        var diff = new DiffEngine().Execute(Build(Nested), Build(project));
        Assert.IsEmpty(diff.ModifiedConstraints);
        Assert.IsEmpty(diff.ModifiedTables);
    }

    [TestMethod]
    [DataRow("((a > 0) AND (a >= 1) AND (a <= 7) AND (a < 9))")]
    [DataRow("((a > 0) AND (a <= 8) AND (a >= 1) AND (a < 9))")]
    [DataRow("((a > 0) AND ((a >= 1) OR (a <= 8)) AND (a < 9))")]
    public void AnythingElseIsAChange(string project)
        => Assert.HasCount(1, new DiffEngine().Execute(Build(Nested), Build(project)).ModifiedConstraints);

    private static DatabaseModel Build(string rendering)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse($"CREATE TABLE public.t (a integer, CONSTRAINT c CHECK {rendering});")]);
        model.Constraints = model.Constraints.ToDictionary(static entry => entry.Key, entry => entry.Value with { ServerRenderedCheck = rendering }, StringComparer.Ordinal);
        return model;
    }
}

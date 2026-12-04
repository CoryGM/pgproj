using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-362: a column moved between two types that only case or quoting sets apart (<c>"Mood"</c> and <c>mood</c>) was never retyped: the retype checks compared
/// the types with letter case ignored, so adding <c>NOT NULL</c> at the same time planned only the <c>SET NOT NULL</c>.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ColumnTypeCaseDeployTests
{
    private const string Types = "CREATE DOMAIN public.\"Mood\" AS text; CREATE DOMAIN public.mood AS text; CREATE TYPE public.\"Text\" AS ENUM ('a'); ";

    [TestMethod]
    public void AColumnMovedToATypeThatOnlyCaseSetsApartIsRetyped()
    {
        var script = new ScriptGenerator().GenerateSqlScript(Generate(BuildModel("\"Mood\""), BuildModel("mood NOT NULL")));

        StringAssert.Contains(script, "ALTER COLUMN \"c\" TYPE mood USING \"c\"::mood;", script);
        StringAssert.Contains(script, "ALTER COLUMN \"c\" SET NOT NULL;", script);
    }

    [TestMethod]
    public void AColumnMovedFromAUserTypeToTheBuiltInOfThatNameIsRetyped()
    {
        var script = new ScriptGenerator().GenerateSqlScript(Generate(BuildModel("\"Text\""), BuildModel("text")));

        StringAssert.Contains(script, "ALTER COLUMN \"c\" TYPE text", script);
    }

    [TestMethod]
    [DataRow("mood", "MOOD")]
    [DataRow("\"Mood\"", "public.\"Mood\"")]
    [DataRow("text", "\"text\"")]
    [DataRow("integer", "INT4")]
    public void TheSameTypeWrittenAnotherWayIsNotRetyped(string oldType, string newType)
    {
        var batch = Generate(BuildModel(oldType), BuildModel(newType));

        Assert.IsEmpty(batch.Operations, new ScriptGenerator().GenerateSqlScript(batch));
    }

    private static OperationBatch Generate(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(
            new DiffEngine().Diff(oldModel, newModel),
            new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static DatabaseModel BuildModel(string column)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Types + $"CREATE TABLE public.t (c {column});")]);
}

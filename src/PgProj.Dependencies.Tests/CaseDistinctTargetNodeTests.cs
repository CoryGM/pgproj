using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-375: the objects the project has were kept in a set that ignored case, so an object the live database alone has (<c>"T"</c>) was taken for the
/// project's when the project had one whose name differs from it only in case (<c>t</c>).
/// </summary>
[TestClass]
public sealed class CaseDistinctTargetNodeTests
{
    [TestMethod]
    public void AnObjectOnlyTheLiveDatabaseHasIsNotTheProjectsWhenTheirNamesDifferOnlyInCase()
    {
        var oldModel = Build("CREATE TABLE t (x int); CREATE TABLE \"T\" (x int);");
        var newModel = Build("CREATE TABLE t (x int);");

        var graph = new DependencyAnalyzer().Analyze(oldModel, newModel);

        Assert.IsTrue(graph.IsTargetNode("public.t"));
        Assert.IsFalse(graph.IsTargetNode("public.T"));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

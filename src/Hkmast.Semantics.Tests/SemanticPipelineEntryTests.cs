// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="SemanticPipeline"/> takes as given: an empty search path is <c>public</c> (G-93), a file with an empty path of its own is read with the project's
/// (G-290), a model with errors is marked as recovering from them, and two equal diagnostics from two files are both kept.
/// </summary>
[TestClass]
public sealed class SemanticPipelineEntryTests
{
    [TestMethod]
    public void AnEmptySearchPathIsPublic()
    {
        var model = new SemanticPipeline().Execute(
            [new PgQueryParser().Parse("CREATE SEQUENCE public.q; CREATE TABLE public.a (id bigint DEFAULT nextval('q'));")],
            searchPath: []);

        CollectionAssert.AreEqual(new[] { "public" }, model.SearchPath.ToArray());
        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void AFileWithAnEmptySearchPathOfItsOwnIsReadWithTheProjects()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE TABLE public.a (id bigint);") with { SearchPath = [] }]);

        Assert.IsEmpty(model.SchemaSearchPaths);
        Assert.IsTrue(model.TryGetTable("public.a", out _));
    }

    [TestMethod]
    public void ThePipelineNeedsItsTrees()
        => Assert.AreEqual("syntaxTrees", Assert.ThrowsExactly<ArgumentNullException>(() => new SemanticPipeline().Execute(null!)).ParamName);

    [TestMethod]
    public void AModelWithAnErrorIsRecovering()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE TABLE public.a (id public.nosuch);")], schemas: ["public"]);

        Assert.IsTrue(model.HasErrors);
        Assert.IsTrue(model.RecoveryActive);
        Assert.IsNotEmpty(model.RecoveryDiagnostics);
    }

    [TestMethod]
    public void TwoEqualWarningsFromTwoFilesAreBothKept()
    {
        var parser = new PgQueryParser();

        var model = new SemanticPipeline().Execute([parser.Parse("SELECT 1;"), parser.Parse("SELECT 1;")]);

        var warnings = model.Diagnostics.Where(static diagnostic => diagnostic.Message.StartsWith("SELECT is not modeled", StringComparison.Ordinal)).ToArray();
        Assert.HasCount(2, warnings);
        Assert.AreEqual(warnings[0], warnings[1]);
    }
}

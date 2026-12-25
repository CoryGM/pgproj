// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): <see cref="ViewSemanticPass"/> refuses a null model, and keeps every diagnostic the passes before it made, two equal ones included.
/// </summary>
[TestClass]
public sealed class ViewSemanticPassTests
{
    [TestMethod]
    public void ANullModelIsRefused()
        => Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new ViewSemanticPass().Execute(null!)).ParamName);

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

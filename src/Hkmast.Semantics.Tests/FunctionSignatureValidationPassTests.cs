// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): <see cref="FunctionSignatureValidationPass"/> refuses a function written with a quoted body and no <c>LANGUAGE</c>, as PostgreSQL does
/// ("no language specified"), and a null model.
/// </summary>
[TestClass]
public sealed class FunctionSignatureValidationPassTests
{
    [TestMethod]
    public void ANullModelIsRefused()
        => Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new FunctionSignatureValidationPass().Execute(null!)).ParamName);

    [TestMethod]
    public void AFunctionWithAQuotedBodyAndNoLanguageIsAnError()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE FUNCTION public.f() RETURNS int AS 'SELECT 1';")]);

        var error = model.Diagnostics.Single(static diagnostic => diagnostic.Source == "FunctionSignatureValidationPass");
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, error.Severity);
        Assert.AreEqual("Function 'public.f()' does not declare a LANGUAGE attribute.", error.Message);
    }
}

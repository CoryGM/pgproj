// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): <see cref="FunctionSignatureValidationPass"/> refuses a function written with a quoted body and no <c>LANGUAGE</c>, as PostgreSQL does
/// ("no language specified"), and a null model. G-478: once (<c>ValidationPass</c> said so too), for a procedure too, and not for a SQL-standard body, which is
/// <c>LANGUAGE sql</c>.
/// </summary>
[TestClass]
public sealed class FunctionSignatureValidationPassTests
{
    [TestMethod]
    public void ANullModelIsRefused()
        => Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new FunctionSignatureValidationPass().Execute(null!)).ParamName);

    [TestMethod]
    [DataRow("CREATE FUNCTION public.f() RETURNS int AS 'SELECT 1';", "Function 'public.f()' does not declare a LANGUAGE attribute.")]
    [DataRow("CREATE PROCEDURE public.f() AS 'SELECT 1';", "Procedure 'public.f()' does not declare a LANGUAGE attribute.")]
    public void ARoutineWithAQuotedBodyAndNoLanguageIsOneError(string sql, string message)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

        var error = model.Diagnostics.Single();
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, error.Severity);
        Assert.AreEqual("FunctionSignatureValidationPass", error.Source);
        Assert.AreEqual(message, error.Message);
    }

    [TestMethod]
    [DataRow("CREATE FUNCTION public.f() RETURNS int RETURN 1;")]
    [DataRow("CREATE FUNCTION public.f() RETURNS int BEGIN ATOMIC SELECT 1; END;")]
    [DataRow("CREATE PROCEDURE public.f() BEGIN ATOMIC SELECT 1; END;")]
    [DataRow("CREATE FUNCTION public.f(a int) RETURNS int IMMUTABLE RETURN a + 1;")]
    public void ASqlStandardBodyWithoutLanguageIsLanguageSql(string sql)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var language = model.Functions.Values.Select(static function => function.Language).Concat(model.Procedures.Values.Select(static procedure => procedure.Language)).Single();
        Assert.AreEqual("sql", language);
    }

    [TestMethod]
    [DataRow("CREATE FUNCTION public.f() RETURNS int LANGUAGE plpgsql RETURN 1;", "Function 'public.f()' is written in LANGUAGE plpgsql with a SQL-standard body (RETURN or BEGIN ATOMIC), which only LANGUAGE sql may have.")]
    [DataRow("CREATE PROCEDURE public.f() LANGUAGE plpgsql BEGIN ATOMIC SELECT 1; END;", "Procedure 'public.f()' is written in LANGUAGE plpgsql with a SQL-standard body (RETURN or BEGIN ATOMIC), which only LANGUAGE sql may have.")]
    public void ASqlStandardBodyInAnotherLanguageIsAnError(string sql, string message)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

        Assert.AreEqual(message, model.Diagnostics.Single(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error).Message);
    }

    [TestMethod]
    public void AWrittenLanguageSqlIsKept()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE FUNCTION public.f() RETURNS int LANGUAGE SQL RETURN 1;")]);

        Assert.AreEqual("sql", model.Functions.Values.Single().Language);
    }
}

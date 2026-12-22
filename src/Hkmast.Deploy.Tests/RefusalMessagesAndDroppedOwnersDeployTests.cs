using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-469: a default on a table the project drops was refused though the script would run, and several refusals showed the model's key, the wrong reason, or
/// the wrong kind.
/// </summary>
[TestClass]
public sealed class RefusalMessagesAndDroppedOwnersDeployTests
{
    [TestMethod]
    public void ADefaultOnATableTheProjectDropsGoesWithTheTable()
    {
        var script = Script(
            "CREATE FUNCTION public.f() RETURNS int LANGUAGE sql AS 'SELECT 1'; CREATE TABLE public.t (id int DEFAULT public.f());",
            "CREATE FUNCTION public.f() RETURNS bigint LANGUAGE sql AS 'SELECT 1::bigint';");

        Assert.DoesNotContain("TODO", script, StringComparison.Ordinal);
        var dropTable = script.IndexOf("DROP TABLE \"public\".\"t\";", StringComparison.Ordinal);
        var dropFunction = script.IndexOf("DROP FUNCTION \"public\".\"f\"();", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, dropTable, script);
        Assert.IsGreaterThan(dropTable, dropFunction, script);
    }

    [TestMethod]
    public void ADomainCheckOnADomainTheProjectDropsGoesWithTheDomain()
    {
        var script = Script(
            "CREATE FUNCTION public.f(int) RETURNS boolean LANGUAGE sql AS 'SELECT true'; CREATE DOMAIN public.d AS int CHECK (public.f(VALUE));",
            "CREATE FUNCTION public.f(int) RETURNS int LANGUAGE sql AS 'SELECT 1';");

        Assert.DoesNotContain("TODO", script, StringComparison.Ordinal);
        Assert.IsGreaterThan(script.IndexOf("DROP DOMAIN", StringComparison.Ordinal), script.IndexOf("DROP FUNCTION", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void ARulesAndAServersKeyIsShownWithoutTheKindItCarries()
    {
        Assert.AreEqual("other.x.r", DatabaseModel.DisplayKey("rule:other.x.r"));
        Assert.AreEqual("sv", DatabaseModel.DisplayKey("server:sv"));
    }

    [TestMethod]
    public void AServerThatChangesItsTypeUnderAForeignTableIsNamedPlainly()
    {
        const string Wrapper = "CREATE FOREIGN DATA WRAPPER w1; ";
        var script = Script(
            Wrapper + "CREATE SERVER sv TYPE 'a' FOREIGN DATA WRAPPER w1; CREATE FOREIGN TABLE public.ft (id int) SERVER sv;",
            Wrapper + "CREATE SERVER sv TYPE 'b' FOREIGN DATA WRAPPER w1; CREATE FOREIGN TABLE public.ft (id int) SERVER sv;");

        Assert.Contains("The server sv changes its wrapper or TYPE", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ADomainThatBecomesAnEnumUnderAColumnSaysSo()
    {
        var script = Script(
            "CREATE DOMAIN public.d AS text; CREATE TABLE public.t (id int PRIMARY KEY, v public.d);",
            "CREATE TYPE public.d AS ENUM ('a', 'b'); CREATE TABLE public.t (id int PRIMARY KEY, v public.d);");

        Assert.Contains("The type public.d changes from a domain to an enum type", script, StringComparison.Ordinal);
        Assert.DoesNotContain("loses or reorders a label", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ATextSearchDictionaryWithoutATemplateIsAnError()
    {
        var model = Build("CREATE TEXT SEARCH DICTIONARY public.d (stopwords = english);");

        Assert.IsTrue(
            model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains("public.d has no TEMPLATE", StringComparison.Ordinal)),
            string.Join("\n", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [TestMethod]
    public void ATextSearchDictionaryWithATemplateIsNot()
    {
        var model = Build("CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple, stopwords = english);");

        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error));
    }
}

using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>G-148: a collation is a model object of its own, keyed by schema and name, with a comparison form for its locale.</summary>
[TestClass]
public sealed class CollationSemanticsTests
{
    [TestMethod]
    public void ACollationIsInTheModelKeyedBySchemaAndName()
    {
        var model = Build("CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);");

        var collation = model.Collations["collation:app.ci"];
        Assert.AreEqual("ci", collation.Name);
        Assert.AreEqual("app", collation.SchemaName);
        Assert.AreEqual("icu", collation.Provider);
        Assert.IsFalse(collation.IsDeterministic);
        Assert.AreEqual(0, model.Diagnostics.Count, string.Join("; ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void ADuplicateCollationIsAnError()
    {
        var model = Build("CREATE COLLATION c (locale = 'C'); CREATE COLLATION c (locale = 'POSIX');");

        Assert.IsTrue(model.HasErrors);
    }

    [TestMethod]
    public void AnIcuLocaleHasOneComparisonFormWhateverItsSeparatorOrCase()
    {
        Assert.AreEqual(CollationLocales.Canonical("icu", "en_US"), CollationLocales.Canonical("icu", "en-us"));
        Assert.AreNotEqual(CollationLocales.Canonical("libc", "en_US"), CollationLocales.Canonical("libc", "en-us"));
        Assert.IsNull(CollationLocales.Canonical("icu", null));
    }

    [TestMethod]
    public void ACopyOfAProjectCollationTakesItsSettings()
    {
        var model = Build("CREATE COLLATION app.src (provider = icu, locale = 'und-u-ks-level2', deterministic = false, rules = '&a<b'); CREATE COLLATION app.copy FROM app.src;");

        var copy = model.Collations["collation:app.copy"];
        Assert.AreEqual("app.src", copy.FromName);
        Assert.IsTrue(copy.IsFromResolved);
        Assert.AreEqual("icu", copy.Provider);
        Assert.AreEqual("und-u-ks-level2", copy.Locale);
        Assert.IsFalse(copy.IsDeterministic);
        Assert.AreEqual("&a<b", copy.Rules);
        Assert.AreEqual(0, model.Diagnostics.Count, string.Join("; ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void ACopyOfALibcProjectCollationTakesBothLocalesWhateverTheOrderOfTheFiles()
    {
        var model = Build("CREATE COLLATION app.copy FROM app.src; CREATE COLLATION app.src (lc_collate = 'C', lc_ctype = 'POSIX');");

        var copy = model.Collations["collation:app.copy"];
        Assert.IsTrue(copy.IsFromResolved);
        Assert.AreEqual("libc", copy.Provider);
        Assert.AreEqual("C", copy.LcCollate);
        Assert.AreEqual("POSIX", copy.LcCtype);
    }

    [TestMethod]
    public void ACopyOfACopyTakesTheSettingsOfTheCollationThatHasThem()
    {
        var model = Build("CREATE COLLATION app.a (provider = icu, locale = 'de'); CREATE COLLATION app.b FROM app.a; CREATE COLLATION app.c FROM app.b;");

        Assert.AreEqual("de", model.Collations["collation:app.c"].Locale);
        Assert.IsTrue(model.Collations["collation:app.c"].IsFromResolved);
    }

    [TestMethod]
    public void AnUnqualifiedSourceIsFoundAlongTheSearchPath()
    {
        var model = Build("CREATE SCHEMA other; CREATE COLLATION other.src (provider = icu, locale = 'fr'); CREATE COLLATION app.copy FROM src;", new[] { "public", "other" });

        Assert.AreEqual("fr", model.Collations["collation:app.copy"].Locale);
    }

    [TestMethod]
    [DataRow("\"C\"")]
    [DataRow("pg_catalog.\"POSIX\"")]
    [DataRow("\"en-US-x-icu\"")]
    public void ACopyOfABuiltInCollationIsLeftForTheServer(string source)
    {
        var model = Build("CREATE COLLATION app.copy FROM " + source + ";");

        var copy = model.Collations["collation:app.copy"];
        Assert.IsFalse(copy.IsFromResolved);
        Assert.IsNotNull(copy.FromName);
        Assert.AreEqual(0, model.Diagnostics.Count, string.Join("; ", model.Diagnostics.Select(static d => d.Message)));
    }

    [TestMethod]
    public void ACopyOfACopyOfABuiltInCollationIsLeftForTheServer()
    {
        var model = Build("CREATE COLLATION app.a FROM \"C\"; CREATE COLLATION app.b FROM app.a;");

        Assert.IsFalse(model.Collations["collation:app.b"].IsFromResolved);
    }

    [TestMethod]
    public void ACycleIsLeftUnresolvedAndDoesNotHang()
    {
        var model = Build("CREATE COLLATION app.a FROM app.b; CREATE COLLATION app.b FROM app.a;");

        Assert.IsFalse(model.Collations["collation:app.a"].IsFromResolved);
        Assert.IsFalse(model.Collations["collation:app.b"].IsFromResolved);
    }

    [TestMethod]
    public void TheDefaultCollationCannotBeCopied()
    {
        var model = Build("CREATE COLLATION app.copy FROM \"default\";");

        Assert.IsTrue(model.HasErrors);
        Assert.IsTrue(model.Diagnostics.Any(static d => d.Message.Contains("cannot copy", StringComparison.Ordinal)), string.Join("; ", model.Diagnostics.Select(static d => d.Message)));
    }

    private static DatabaseModel Build(string sql, string[]? searchPath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath);
}

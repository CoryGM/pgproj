namespace PgProj.Parser.Tests;

/// <summary>
/// G-148: <c>CREATE COLLATION</c> with options is read instead of being warned about and ignored (G-106): its schema and name, provider, locale (or <c>LC_COLLATE</c> and
/// <c>LC_CTYPE</c>), determinism, and rules. <c>FROM</c> another collation (G-397) is read with the name it copies.
/// </summary>
[TestClass]
public sealed class CollationParsingTests
{
    [TestMethod]
    public void AnIcuCollationIsReadWithItsLocaleAndDeterminism()
    {
        var tree = new PgQueryParser().Parse("CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);");
        var node = tree.Collations.Single();

        Assert.AreEqual(0, tree.Diagnostics.Count);
        Assert.AreEqual("ci", node.Name);
        Assert.AreEqual("app", node.SchemaName);
        Assert.AreEqual("icu", node.Provider);
        Assert.AreEqual("und-u-ks-level2", node.Locale);
        Assert.IsNull(node.LcCollate);
        Assert.IsFalse(node.IsDeterministic);
    }

    [TestMethod]
    public void ALibcCollationTakesBothLocalesFromLocaleOrFromTheTwoOptions()
    {
        var both = new PgQueryParser().Parse("CREATE COLLATION c1 (locale = 'C');").Collations.Single();
        var apart = new PgQueryParser().Parse("CREATE COLLATION IF NOT EXISTS c2 (lc_collate = 'C', lc_ctype = 'POSIX');").Collations.Single();

        Assert.AreEqual("libc", both.Provider);
        Assert.AreEqual("C", both.LcCollate);
        Assert.AreEqual("C", both.LcCtype);
        Assert.IsNull(both.Locale);
        Assert.IsTrue(both.IsDeterministic);
        Assert.AreEqual("C", apart.LcCollate);
        Assert.AreEqual("POSIX", apart.LcCtype);
        Assert.AreEqual("public", both.SchemaName);
    }

    [TestMethod]
    public void RulesAreReadAndTheVersionIsNot()
    {
        var node = new PgQueryParser().Parse("CREATE COLLATION s.c4 (provider = icu, locale = 'en', rules = '&a<b', version = '1.0');").Collations.Single();

        Assert.AreEqual("&a<b", node.Rules);
    }

    [TestMethod]
    [DataRow("CREATE COLLATION c3 FROM \"C\";", "c3", "public", "C")]
    [DataRow("CREATE COLLATION app.ci FROM \"POSIX\";", "ci", "app", "POSIX")]
    [DataRow("CREATE COLLATION app.ci FROM pg_catalog.\"C\";", "ci", "app", "pg_catalog.C")]
    [DataRow("CREATE COLLATION app.ci FROM app.\"Src\";", "ci", "app", "app.Src")]
    [DataRow("CREATE COLLATION IF NOT EXISTS app.ci FROM src;", "ci", "app", "src")]
    public void TheFromFormIsReadWithTheNameItCopies(string sql, string name, string schema, string from)
    {
        var tree = new PgQueryParser().Parse(sql);
        var node = tree.Collations.Single();

        Assert.AreEqual(0, tree.Diagnostics.Count, string.Join("; ", tree.Diagnostics.Select(static d => d.Message)));
        Assert.AreEqual(name, node.Name);
        Assert.AreEqual(schema, node.SchemaName);
        Assert.AreEqual(from, node.FromName);
    }

    [TestMethod]
    public void ACollationMadeWithOptionsHasNoSource()
    {
        Assert.IsNull(new PgQueryParser().Parse("CREATE COLLATION app.ci (locale = 'C');").Collations.Single().FromName);
    }

    [TestMethod]
    public void ACreatedCollationIsNoLongerReportedAsUnmodeled()
    {
        Assert.AreEqual(0, new PgQueryParser().Parse("CREATE COLLATION app.ci (provider = icu, locale = 'und');").Diagnostics.Count);
    }
}

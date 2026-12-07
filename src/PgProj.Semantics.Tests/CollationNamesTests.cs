namespace PgProj.Semantics.Tests;

/// <summary>G-156: two spellings of a collation's name are the same collation: quotes, <c>pg_catalog.</c>, case, a bare name against a qualified one, and none against <c>default</c>.</summary>
[TestClass]
public sealed class CollationNamesTests
{
    [TestMethod]
    [DataRow("C", "pg_catalog.C")]
    [DataRow("\"C\"", "pg_catalog.\"C\"")]
    [DataRow("en_US", "pg_catalog.\"en_US\"")]
    [DataRow("app.ci", "ci")]
    [DataRow(null, "default")]
    [DataRow("", "pg_catalog.\"default\"")]
    [DataRow(null, null)]
    public void TwoSpellingsOfOneCollationAreTheSame(string? first, string? second)
    {
        Assert.IsTrue(CollationNames.Same(first, second));
        Assert.IsTrue(CollationNames.Same(second, first));
    }

    [TestMethod]
    [DataRow("C", "POSIX")]
    [DataRow("app.ci", "other.ci")]
    [DataRow("C", null)]
    [DataRow("app.ci", "C")]
    [DataRow("app.\"CI\"", "app.ci")]
    [DataRow("\"Ci\"", "ci")]
    public void DifferentCollationsAreNotTheSame(string? first, string? second)
    {
        Assert.IsFalse(CollationNames.Same(first, second));
        Assert.IsFalse(CollationNames.Same(second, first));
    }

    [TestMethod]
    public void AnUnqualifiedNameWrittenInACreateSchemaIsTheSchemasCollation_WhenItHasOne()
    {
        // G-416: c is in s and in public; written inside CREATE SCHEMA s it is s.c, written on its own in s it is public.c.
        var model = new SemanticPipeline().Execute([new PgProj.Parser.PgQueryParser().Parse(
            "CREATE COLLATION s.c (provider = icu, locale = 'und'); CREATE COLLATION public.c (provider = icu, locale = 'und-u-ks-level2', deterministic = false);")]);

        Assert.IsTrue(CollationNames.Same("c", model, "s", "s", "s.c", model, "s", null));
        Assert.IsFalse(CollationNames.Same("c", model, "s", "s", "public.c", model, "s", null));
        Assert.IsTrue(CollationNames.Same("c", model, "s", null, "public.c", model, "s", null));
        Assert.IsFalse(CollationNames.Same("c", model, "s", null, "s.c", model, "s", null));
    }
}

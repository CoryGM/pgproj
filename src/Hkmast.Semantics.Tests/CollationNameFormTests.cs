// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// The forms <see cref="CollationNames"/> gives a collation's name (G-155, G-156, G-355, G-397): the project's collation a name finds, along the search path and
/// then in the object's own schema; the plain, comparable, and resolved forms; a quoted part with a dot or a doubled quote in it; and the arguments it refuses.
/// </summary>
[TestClass]
public sealed class CollationNameFormTests
{
    private const string TwoCollations = "CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'und'); CREATE COLLATION public.ci (provider = icu, locale = 'und'); ";

    [TestMethod]
    public void AnUnqualifiedNameIsFoundAlongTheSearchPathBeforeTheObjectsOwnSchema()
    {
        var model = Build(TwoCollations);

        Assert.AreEqual("collation:public.ci", CollationNames.FindDeclared("ci", model, "app")?.Key);
    }

    [TestMethod]
    public void AnUnqualifiedNameOffThePathIsFoundInTheObjectsOwnSchema()
    {
        var model = Build("CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'und');");

        Assert.AreEqual("collation:app.ci", CollationNames.FindDeclared("ci", model, "app")?.Key);
    }

    [TestMethod]
    public void WithNoObjectSchemaAnUnqualifiedNameIsLookedForInPublicLast()
    {
        var model = Build("CREATE SCHEMA app; CREATE COLLATION public.ci (provider = icu, locale = 'und');", "app");

        Assert.AreEqual("collation:public.ci", CollationNames.FindDeclared("ci", model, null)?.Key);
    }

    [TestMethod]
    public void AQuotedNameWithADotIsOneName()
    {
        var model = Build("CREATE COLLATION public.\"a.b\" (provider = icu, locale = 'und');");

        Assert.AreEqual("a.b", CollationNames.FindDeclared("\"a.b\"", model, "public")?.Name);
        Assert.AreEqual("a.b", CollationNames.Comparable("pg_catalog.\"a.b\""));
    }

    [TestMethod]
    public void ADoubledQuoteInAQuotedNameIsOneQuote()
    {
        Assert.AreEqual("a\"b", CollationNames.Comparable("\"a\"\"b\""));
        Assert.AreEqual("app.a\"b", CollationNames.Comparable("app.\"a\"\"b\""));
    }

    [TestMethod]
    [DataRow("public.ci", "ci")]
    [DataRow("pg_catalog.\"C\"", "C")]
    [DataRow("app.ci", "app.ci")]
    [DataRow("ci", "ci")]
    [DataRow("\"Ci\"", "Ci")]
    public void TheComparableFormDropsQuotesAndAPgCatalogOrPublicSchema(string name, string expected)
        => Assert.AreEqual(expected, CollationNames.Comparable(name));

    [TestMethod]
    [DataRow(null, "")]
    [DataRow("  ", "")]
    [DataRow("default", "")]
    [DataRow("pg_catalog.\"default\"", "")]
    [DataRow("pg_catalog.\"C\"", "C")]
    [DataRow("app.ci", "app.ci")]
    public void AFieldsComparableCollationIsEmptyForNoneOrDefault(string? name, string expected)
        => Assert.AreEqual(expected, CollationNames.FieldComparable(name));

    [TestMethod]
    [DataRow("\"C\"", "c")]
    [DataRow("pg_catalog.\"C\"", "c")]
    [DataRow("PG_CATALOG.\"POSIX\"", "posix")]
    [DataRow(" app.\"CI\" ", "app.ci")]
    public void ThePlainFormHasNoQuotesNoPgCatalogAndLowerCase(string name, string expected)
        => Assert.AreEqual(expected, CollationNames.Plain(name));

    [TestMethod]
    public void TheResolvedFormNamesTheSchemaUnlessItIsPgCatalogOrPublic()
    {
        Assert.IsNull(CollationNames.Resolved(null, null, null));
        Assert.IsNull(CollationNames.Resolved("  ", null, null));
        Assert.AreEqual("C", CollationNames.Resolved("pg_catalog.\"C\"", null, null));
        Assert.AreEqual("ci", CollationNames.Resolved("public.ci", null, null));
        Assert.AreEqual("app.ci", CollationNames.Resolved("app.ci", null, null));
        Assert.AreEqual("app.ci", CollationNames.Resolved("ci", Build("CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'und');", "app", "public"), "app"));
    }

    [TestMethod]
    public void AnUnqualifiedDefaultIsPgCatalogsEvenWhenTheProjectHasACollationOfThatName()
    {
        // pg_catalog is searched first, so COLLATE "default" is the built-in default, not public."default".
        var model = Build("CREATE COLLATION public.\"default\" (provider = icu, locale = 'und');");

        Assert.IsFalse(CollationNames.Same("default", model, "public", "public.\"default\"", model, "public"));
        Assert.IsTrue(CollationNames.Same("default", model, "public", null, model, "public"));
    }

    [TestMethod]
    public void TheHelpersRefuseAMissingArgument()
    {
        var model = Build("CREATE TABLE public.t (a int);");

        Assert.ThrowsExactly<ArgumentNullException>(() => CollationNames.FindDeclared(null!, model, "public"));
        Assert.ThrowsExactly<ArgumentNullException>(() => CollationNames.FindDeclared("ci", null!, "public"));
        Assert.ThrowsExactly<ArgumentNullException>(() => CollationNames.Plain(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => CollationNames.Comparable(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => CollationNames.FieldComparable((CompositeTypeFieldDefinition)null!));
    }

    [TestMethod]
    public void ADoubledQuoteKeepsTheNameQuotedSoADotAfterItIsPartOfTheName()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE COLLATION public.\"a\"\".b\" (provider = icu, locale = 'und');")]);

        Assert.IsNotNull(CollationNames.FindDeclared("\"a\"\".b\"", model, "public"));
    }

    private static DatabaseModel Build(string sql, params string[] searchPath)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath.Length > 0 ? searchPath : null);
}

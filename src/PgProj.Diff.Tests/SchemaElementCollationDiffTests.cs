using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-416: a <c>COLLATE c</c> written without a schema on an object inside <c>CREATE SCHEMA s ...</c> names <c>s.c</c> when <c>s</c> has one, as PostgreSQL finds it
/// (<c>s</c> is first on the path while it creates the element, G-415), even when the project's <c>searchPath</c> reaches another collation <c>c</c> first. The
/// comparison resolved it along the project's path alone, so it took <c>public.c</c> for it and called a deployed <c>s.c</c> a change, or a changed one no change.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class SchemaElementCollationDiffTests
{
    private const string Collations = "CREATE COLLATION s.c (provider = icu, locale = 'und'); CREATE COLLATION public.c (provider = icu, locale = 'und-u-ks-level2', deterministic = false); ";

    private static string Element(string collation) => $"CREATE SCHEMA s CREATE TABLE t (id int, n text COLLATE {collation});";

    private static string Own(string collation) => $"CREATE SCHEMA s; CREATE TABLE s.t (id int, n text COLLATE {collation});";

    [TestMethod]
    public void AnElementsColumnCollation_IsTheSchemasWhenItHasOne_SoItIsTheSameAsTheQualifiedName()
    {
        var element = Build(Collations + Element("c"));

        Assert.IsFalse(Differs(element, Build(Collations + Own("s.c"))), "c written in CREATE SCHEMA s is s.c");
        Assert.IsFalse(Differs(Build(Collations + Own("s.c")), element), "the other direction");
        Assert.IsFalse(Differs(element, Build(Collations + Element("c"))), "a model against itself");
    }

    [TestMethod]
    public void AnElementsColumnCollation_IsNotTheOneOnThePathWhenTheSchemaHasOne()
    {
        var element = Build(Collations + Element("c"));

        Assert.IsTrue(Differs(element, Build(Collations + Own("public.c"))), "c written in CREATE SCHEMA s is not public.c");
        Assert.IsTrue(Differs(Build(Collations + Own("public.c")), element), "the other direction");
    }

    [TestMethod]
    public void AnElementsColumnCollation_IsTheSchemasWithAProjectSearchPath()
    {
        string[] path = ["app", "public"];
        var element = Build("CREATE SCHEMA app; CREATE COLLATION app.c (provider = icu, locale = 'und-u-ks-level2', deterministic = false); " + Collations + Element("c"), path);

        Assert.IsFalse(Differs(element, Build("CREATE SCHEMA app; CREATE COLLATION app.c (provider = icu, locale = 'und-u-ks-level2', deterministic = false); " + Collations + Own("s.c"), path)));
        Assert.IsTrue(Differs(element, Build("CREATE SCHEMA app; CREATE COLLATION app.c (provider = icu, locale = 'und-u-ks-level2', deterministic = false); " + Collations + Own("app.c"), path)));
    }

    [TestMethod]
    public void AColumnOfATableWrittenOnItsOwn_IsStillTheCollationTheProjectsPathFinds()
    {
        var own = Build(Collations + Own("c"));

        Assert.IsFalse(Differs(own, Build(Collations + Own("public.c"))), "c written on its own is public.c, as PostgreSQL finds it on the session's path");
        Assert.IsTrue(Differs(own, Build(Collations + Own("s.c"))), "and is not s.c");
    }

    [TestMethod]
    public void AnElementsColumnCollationOnlyTheSchemaHas_IsTheSchemasToo()
    {
        var element = Build("CREATE COLLATION s.c (provider = icu, locale = 'und'); " + Element("c"));

        Assert.IsFalse(Differs(element, Build("CREATE COLLATION s.c (provider = icu, locale = 'und'); " + Own("s.c"))));
    }

    [TestMethod]
    public void AnElementsIndexKeyCollation_IsTheSchemasWhenItHasOne()
    {
        string Index(string collation) => $"CREATE SCHEMA s CREATE TABLE t (id int, n text) CREATE INDEX i ON t (n COLLATE {collation});";
        string IndexOwn(string collation) => $"CREATE SCHEMA s CREATE TABLE t (id int, n text); CREATE INDEX i ON s.t (n COLLATE {collation});";
        var element = Build(Collations + Index("c"));

        Assert.IsFalse(Differs(element, Build(Collations + IndexOwn("s.c"))), "c written in CREATE SCHEMA s is s.c");
        Assert.IsTrue(Differs(element, Build(Collations + IndexOwn("public.c"))), "and is not public.c");
        Assert.IsFalse(Differs(Build(Collations + IndexOwn("c")), Build(Collations + IndexOwn("public.c"))), "written on its own it is the path's");
    }

    private static bool Differs(DatabaseModel first, DatabaseModel second)
    {
        var changes = new DiffEngine().Diff(first, second);
        return changes.Added.Count + changes.Removed.Count + changes.Modified.Count > 0;
    }

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? searchPath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath);
}

// G-460 (package P5)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// The columns a child (<c>INHERITS</c>, G-194) or a partition (<c>PARTITION OF</c>, G-24c) takes from its parent, and what the child says of them itself: its own
/// default (G-237), NOT NULL (G-253) and comment (G-468) on an inherited column.
/// </summary>
[TestClass]
public sealed class InheritedColumnSemanticsTests
{
    [TestMethod]
    public void ASubPartitionDeclaredBeforeItsParentsGetsTheirColumns()
    {
        var model = Build("""
            CREATE TABLE public.r11 PARTITION OF public.r1 FOR VALUES IN (1);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.r (a integer, b integer) PARTITION BY LIST (a);
            """);

        CollectionAssert.AreEqual(new[] { "a", "b" }, model.Tables["public.r11"].Columns.Select(static column => column.Name).ToArray());
        Assert.AreEqual("public.r11.a", model.Tables["public.r11"].Columns[0].Key);
    }

    [TestMethod]
    public void APartitionOfATableTheProjectLacksIsReportedAndHasNoColumns()
    {
        var model = Build("CREATE TABLE public.r1 PARTITION OF public.missing FOR VALUES IN (1);");

        Assert.AreEqual(0, model.Tables["public.r1"].Columns.Count);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Message.Contains("public.missing", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void APartitionMadeFirstKeepsItsColumnsOnlyWhenTheirOrderDiffersFromItsParents()
    {
        var model = Build("""
            CREATE TABLE public.r (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.same (a integer, b integer);
            CREATE TABLE public.other (b integer, a integer);
            ALTER TABLE public.r ATTACH PARTITION public.same FOR VALUES IN (1);
            ALTER TABLE public.r ATTACH PARTITION public.other FOR VALUES IN (2);
            """);

        Assert.IsFalse(model.Tables["public.same"].PartitionKeepsOwnColumns);
        Assert.IsTrue(model.Tables["public.other"].PartitionKeepsOwnColumns);
    }

    [TestMethod]
    public void APartitionMadeFirstKeepsItsColumnsWhenItNamesANotNullItsParentDoesNotHave()
    {
        // PostgreSQL's default name for the parent's constraint, on a column the parent leaves nullable, is still not the parent's.
        var model = Build("""
            CREATE TABLE public.r (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.r1 (a integer, b integer CONSTRAINT r_b_not_null NOT NULL);
            ALTER TABLE public.r ATTACH PARTITION public.r1 FOR VALUES IN (1);
            """);

        Assert.IsTrue(model.Tables["public.r1"].PartitionKeepsOwnColumns);
    }

    [TestMethod]
    public void APartitionMadeFirstThatNamesItsParentsNotNullAsTheParentDoesIsCreatedAsAPartition()
    {
        var model = Build("""
            CREATE TABLE public.r (a integer, b integer CONSTRAINT pb NOT NULL, c integer NOT NULL) PARTITION BY LIST (a);
            CREATE TABLE public.r1 (a integer, b integer CONSTRAINT pb NOT NULL, c integer CONSTRAINT r_c_not_null NOT NULL);
            ALTER TABLE public.r ATTACH PARTITION public.r1 FOR VALUES IN (1);
            """);

        Assert.IsFalse(model.Tables["public.r1"].PartitionKeepsOwnColumns);
    }

    [TestMethod]
    public void AnInheritedColumnHasNoStatedNotNullCommentOfItsOwn()
    {
        var model = Build("""
            CREATE TABLE public.r (a integer NOT NULL) PARTITION BY LIST (a);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);
            CREATE TABLE public.p (a integer NOT NULL);
            CREATE TABLE public.c (b integer) INHERITS (public.p);
            """);

        Assert.IsFalse(model.Tables["public.r1"].Columns[0].NotNullCommentStated);
        Assert.IsNull(model.Tables["public.r1"].Columns[0].NotNullComment);
        Assert.IsFalse(model.Tables["public.c"].Columns[0].NotNullCommentStated);
    }

    [TestMethod]
    public void AChildWaitsForEveryParentThatInheritsToHaveItsColumns()
    {
        // The child comes first, and only its second parent inherits: it takes that parent's columns once the parent has its own parent's.
        var model = Build("""
            CREATE TABLE public.c (z integer) INHERITS (public.q, public.p);
            CREATE TABLE public.p (pc integer) INHERITS (public.gp);
            CREATE TABLE public.gp (g integer);
            CREATE TABLE public.q (qc integer);
            """);

        CollectionAssert.AreEqual(new[] { "qc", "g", "pc", "z" }, model.Tables["public.c"].Columns.Select(static column => column.Name).ToArray());
    }

    [TestMethod]
    public void ANotNullNoInheritIsNotTheChilds()
    {
        var model = Build("""
            CREATE TABLE public.p (a integer CONSTRAINT pa NOT NULL NO INHERIT);
            CREATE TABLE public.c (b integer) INHERITS (public.p);
            """);
        var inherited = model.Tables["public.c"].Columns[0];

        Assert.IsTrue(model.Tables["public.p"].Columns[0].NotNullNoInherit);
        Assert.IsNull(inherited.IsNullable);
        Assert.IsNull(inherited.NotNullName);
        Assert.IsFalse(inherited.NotNullNoInherit);
    }

    [TestMethod]
    public void AChildThatListsAnInheritedGeneratedColumnKeepsTheParentsGenerationInItsDeclaration()
    {
        var model = Build("""
            CREATE TABLE public.p (a integer, b integer GENERATED ALWAYS AS (a * 2) STORED);
            CREATE TABLE public.c (a integer, b integer) INHERITS (public.p);
            """);
        var b = model.Tables["public.c"].Columns.Single(static column => column.Name == "b");

        Assert.IsTrue(b.IsGenerated);
        Assert.IsTrue(b.GenerationIsInherited);
        Assert.IsTrue(b.DeclarationNode!.IsGenerated);
        Assert.AreEqual(model.Tables["public.p"].Columns[1].NormalizedGeneratedExpression, b.NormalizedGeneratedExpression);
    }

    [TestMethod]
    public void AChildsOwnNotNullOnAnInheritedColumnHasItsOwnName()
    {
        var model = Build("""
            CREATE TABLE public.p (a integer CONSTRAINT pa NOT NULL);
            CREATE TABLE public.c (b integer, CONSTRAINT foo NOT NULL a) INHERITS (public.p);
            """);
        var a = model.Tables["public.c"].Columns[0];

        Assert.IsFalse(a.IsNullable);
        Assert.AreEqual("foo", a.NotNullName);
        Assert.IsTrue(a.OwnsInheritedNotNull);
        Assert.IsFalse(a.NotNullIsNotValid);
        Assert.IsNull(a.NotNullConstraintName);
    }

    [TestMethod]
    public void APartitionsUnnamedNotNullOnAColumnItTakesKeepsItsParentsName()
    {
        var model = Build("""
            CREATE TABLE public.r (a integer CONSTRAINT pa NOT NULL) PARTITION BY LIST (a);
            CREATE TABLE public.r1 PARTITION OF public.r (a NOT NULL) FOR VALUES IN (1);
            """);
        var a = model.Tables["public.r1"].Columns[0];

        Assert.IsTrue(a.OwnsInheritedNotNull);
        Assert.AreEqual("pa", a.NotNullName);
    }

    [TestMethod]
    public void AChildsOwnDefaultAndCommentOnItsFirstInheritedColumnAreApplied()
    {
        var model = Build("""
            CREATE TABLE public.p (a integer, b integer);
            CREATE TABLE public.c () INHERITS (public.p);
            ALTER TABLE ONLY public.c ALTER COLUMN a SET DEFAULT 5;
            COMMENT ON COLUMN public.c.a IS 'the child''s';
            """);
        var a = model.Tables["public.c"].Columns[0];

        Assert.AreEqual("5", a.RawDefaultExpression);
        Assert.IsTrue(a.OverridesInheritedDefault);
        Assert.AreEqual("5", a.DeclarationNode!.RawDefaultExpression);
        Assert.AreEqual("the child's", a.Comment);
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Source == "InheritedColumnDefaultPass"));
    }

    [TestMethod]
    public void AChildsNotNullOnAColumnItDoesNotInheritIsReported()
    {
        var model = Build("""
            CREATE TABLE public.p (a integer);
            CREATE TABLE public.c (b integer, CONSTRAINT foo NOT NULL zz) INHERITS (public.p);
            """);

        var diagnostic = model.Diagnostics.Single(static diagnostic => diagnostic.Source == "InheritedColumnDefaultPass");
        StringAssert.Contains(diagnostic.Message, "public.c.zz");
        CollectionAssert.AreEqual(new bool?[] { null, null }, model.Tables["public.c"].Columns.Select(static column => column.IsNullable).ToArray());
    }

    [TestMethod]
    public void AChildsCommentOnAColumnItDoesNotHaveIsReported()
    {
        var model = Build("""
            CREATE TABLE public.p (a integer);
            CREATE TABLE public.c (b integer) INHERITS (public.p);
            COMMENT ON COLUMN public.c.zz IS 'x';
            """);

        var diagnostic = model.Diagnostics.Single(static diagnostic => diagnostic.Source == "InheritedColumnDefaultPass");
        StringAssert.Contains(diagnostic.Message, "public.c.zz");
        Assert.IsTrue(model.Tables["public.c"].Columns.All(static column => column.Comment is null));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

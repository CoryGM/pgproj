// G-460 (package P5)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What the constraint pass attaches: a constraint only to the table it names, and a comment (<c>COMMENT ON CONSTRAINT</c>, G-161; on a
/// column's NOT NULL, G-235; <c>COMMENT ON INDEX</c> naming a key's or an exclusion constraint's index, G-295) only to what it names, an empty one as none.
/// </summary>
[TestClass]
public sealed class ConstraintPassSemanticsTests
{
    [TestMethod]
    public void AConstraintOnATableTheProjectLacksIsNotAttachedToASameNamedTableInAnotherSchema()
    {
        var model = Build("""
            CREATE SCHEMA s;
            CREATE TABLE s.t (a integer);
            ALTER TABLE public.t ADD CONSTRAINT c CHECK (a > 0);
            """);

        Assert.AreEqual(0, model.Tables["s.t"].ConstraintKeys.Count);
        Assert.IsTrue(model.Constraints.ContainsKey("public.t.c"));
    }

    [TestMethod]
    public void AnEmptyCommentOnAConstraintIsStatedAsNone()
    {
        var model = Build("""
            CREATE TABLE public.t (a integer, CONSTRAINT c CHECK (a > 0), CONSTRAINT k UNIQUE (a), b integer CONSTRAINT bn NOT NULL);
            COMMENT ON CONSTRAINT c ON public.t IS '';
            COMMENT ON INDEX public.k IS '';
            COMMENT ON CONSTRAINT bn ON public.t IS '';
            """);

        Assert.IsNull(model.Constraints["public.t.c"].Comment);
        Assert.IsTrue(model.Constraints["public.t.c"].CommentStated);
        Assert.IsNull(model.Constraints["public.t.k"].IndexComment);
        Assert.IsTrue(model.Constraints["public.t.k"].IndexCommentStated);
        var b = model.Tables["public.t"].Columns.Single(static column => column.Name == "b");
        Assert.IsNull(b.NotNullComment);
        Assert.IsTrue(b.NotNullCommentStated);
    }

    [TestMethod]
    public void ACommentOnAColumnsNamedNotNullIsTheColumns()
    {
        var model = Build("""
            CREATE TABLE public.t (a integer CONSTRAINT an NOT NULL, b integer);
            COMMENT ON CONSTRAINT an ON public.t IS 'never null';
            """);

        var a = model.Tables["public.t"].Columns[0];
        Assert.AreEqual("never null", a.NotNullComment);
        Assert.IsTrue(a.NotNullCommentStated);
        Assert.IsFalse(model.Tables["public.t"].Columns[1].NotNullCommentStated);
    }

    [TestMethod]
    public void ACommentOnTheIndexOfAKeyOrAnExclusionConstraintIsTheConstraintsAndNotACheckConstraints()
    {
        var model = Build("""
            CREATE TABLE public.t (a integer, b integer, CONSTRAINT c1 CHECK (a > 0), CONSTRAINT k UNIQUE (a), CONSTRAINT x EXCLUDE USING btree (b WITH =));
            COMMENT ON INDEX public.c1 IS 'not an index';
            COMMENT ON INDEX public.k IS 'the key''s';
            COMMENT ON INDEX public.x IS 'the exclusion''s';
            """);

        Assert.IsNull(model.Constraints["public.t.c1"].IndexComment);
        Assert.IsFalse(model.Constraints["public.t.c1"].IndexCommentStated);
        Assert.AreEqual("the key's", model.Constraints["public.t.k"].IndexComment);
        Assert.AreEqual("the exclusion's", model.Constraints["public.t.x"].IndexComment);
    }

    [TestMethod]
    public void ACommentOnAKeysIndexIsOnlyForTheKeyInTheSchemaItNames()
    {
        // s has an index named k too, and t2's key is in s: neither is public.k.
        var model = Build("""
            CREATE SCHEMA s;
            CREATE TABLE public.t (a integer, CONSTRAINT k UNIQUE (a));
            CREATE TABLE s.u (a integer);
            CREATE INDEX k ON s.u (a);
            CREATE TABLE s.t2 (a integer, CONSTRAINT j UNIQUE (a));
            COMMENT ON INDEX public.k IS 'public.k';
            COMMENT ON INDEX public.j IS 'no public.j';
            """);

        Assert.AreEqual("public.k", model.Constraints["public.t.k"].IndexComment);
        Assert.IsNull(model.Constraints["s.t2.j"].IndexComment);
        Assert.IsFalse(model.Constraints["s.t2.j"].IndexCommentStated);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

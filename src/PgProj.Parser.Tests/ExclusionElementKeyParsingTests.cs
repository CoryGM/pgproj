namespace PgProj.Parser.Tests;

/// <summary>G-354: an exclusion constraint's element is an index key; its collation, operator class (with options) and ordering are read as an index key's are.</summary>
[TestClass]
public sealed class ExclusionElementKeyParsingTests
{
    [TestMethod]
    public void TheElementsCollationOperatorClassAndOrderingAreRead()
    {
        var tree = new PgQueryParser().Parse(
            "CREATE TABLE public.t (n text, v tsvector, CONSTRAINT t_ex EXCLUDE USING btree (n COLLATE app.ci text_pattern_ops DESC NULLS LAST WITH =, (lower(n)) COLLATE \"C\" WITH =, v tsvector_ops (siglen = 8) WITH =, n WITH =));");

        Assert.IsFalse(tree.HasErrors, string.Join(Environment.NewLine, tree.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var elements = tree.Constraints.Single(static c => c.ConstraintType == "CONSTR_EXCLUSION").ExclusionElements;

        Assert.AreEqual("app.ci", elements[0].CollationName);
        Assert.AreEqual("text_pattern_ops", elements[0].OperatorClassName);
        Assert.IsTrue(elements[0].IsDescending);
        Assert.IsFalse(elements[0].NullsFirst);

        Assert.AreEqual("C", elements[1].CollationName);
        Assert.IsNotNull(elements[1].RawExpression);

        Assert.AreEqual("tsvector_ops", elements[2].OperatorClassName);
        CollectionAssert.AreEqual(new[] { "siglen = 8" }, elements[2].OperatorClassOptions.ToArray());

        Assert.IsNull(elements[3].CollationName);
        Assert.IsNull(elements[3].OperatorClassName);
        Assert.IsFalse(elements[3].IsDescending);
        Assert.IsNull(elements[3].NullsFirst);
    }

    [TestMethod]
    public void TheWherePredicatesTreeIsKeptBesideItsText()
    {
        // G-366: the tree is what the predicate is compared by when the server has not rendered it.
        var constraints = new PgQueryParser().Parse(
            "CREATE TABLE public.t (id int, s text, CONSTRAINT t_ex EXCLUDE USING btree (id WITH =) WHERE (s = 'live'), CONSTRAINT t_ex2 EXCLUDE USING btree (id WITH =));").Constraints;

        var withWhere = constraints.Single(static c => c.Name == "t_ex");
        Assert.IsNotNull(withWhere.RawExclusionPredicateExpression);
        StringAssert.Contains(withWhere.ExclusionPredicateAst, "\"A_Expr\"");
        Assert.IsNull(constraints.Single(static c => c.Name == "t_ex2").ExclusionPredicateAst);
    }
}

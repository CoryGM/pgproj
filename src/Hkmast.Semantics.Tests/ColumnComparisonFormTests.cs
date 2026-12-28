// G-460 (package P5)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// The forms a column, a table's partition bound, and a view's column comments are compared in (G-97, G-101, G-102, G-216, G-222, G-45): which of the two
/// renderings is compared, what a type's signature is, and that the helpers refuse a missing argument.
/// </summary>
[TestClass]
public sealed class ColumnComparisonFormTests
{
    [TestMethod]
    public void TwoGeneratedColumnsWithPostgresRenderingsCompareTheRenderings()
    {
        var column = Column("CREATE TABLE public.t (a integer, b integer GENERATED ALWAYS AS (a + 1) STORED);", "b");
        var old = column with { ServerRenderedGeneratedExpression = "(a + 1)" };
        var @new = column with { ServerRenderedGeneratedExpression = "(a + 1)" };

        var (oldForm, newForm) = ColumnDefinition.GetComparableGeneratedExpressions(old, @new);

        Assert.AreEqual("(a + 1)", oldForm);
        Assert.AreEqual("(a + 1)", newForm);
    }

    [TestMethod]
    public void AGeneratedColumnWithOnlyOneRenderingComparesTheParsedForms()
    {
        var column = Column("CREATE TABLE public.t (a integer, b integer GENERATED ALWAYS AS (a + 1) STORED);", "b");
        var old = column with { ServerRenderedGeneratedExpression = "(a + 1)" };

        var (oldForm, newForm) = ColumnDefinition.GetComparableGeneratedExpressions(old, column);

        Assert.AreEqual(column.NormalizedGeneratedExpression, oldForm);
        Assert.AreEqual(column.NormalizedGeneratedExpression, newForm);
        Assert.AreNotEqual("(a + 1)", oldForm);
    }

    [TestMethod]
    public void AGeneratedColumnHasNoComparableDefaultEvenWithADefaultText()
    {
        var column = Column("CREATE TABLE public.t (a integer DEFAULT 1);", "a");
        Assert.IsNotNull(column.GetComparableDefaultExpression());

        var generated = column with { IsGenerated = true };

        Assert.IsNull(generated.GetComparableDefaultExpression());
    }

    [TestMethod]
    public void ADefaultIsComparedByRenderingOnlyWhenNeitherColumnIsGenerated()
    {
        var column = Column("CREATE TABLE public.t (a integer DEFAULT 1);", "a");
        var generatedOld = column with { IsGenerated = true, ServerRenderedDefault = "7" };
        var plainNew = column with { ServerRenderedDefault = "7" };

        var (oldForm, newForm) = ColumnDefinition.GetComparableDefaultExpressions(generatedOld, plainNew);

        Assert.IsNull(oldForm);
        Assert.AreEqual(column.GetComparableDefaultExpression(), newForm);
        Assert.AreNotEqual("7", newForm);
    }

    [TestMethod]
    public void TwoPartitionsWithOneRenderedBoundCompareTheBoundsAsWritten()
    {
        var model = Build("""
            CREATE TABLE public.r (a integer) PARTITION BY LIST (a);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);
            """);
        var table = model.Tables["public.r1"];
        var old = table with { ServerRenderedPartitionBound = "FOR VALUES IN (1)" };

        var (oldBound, newBound) = TableDefinition.GetComparablePartitionBounds(old, table);

        Assert.AreEqual(table.PartitionBoundRaw, oldBound);
        Assert.AreEqual(table.PartitionBoundRaw, newBound);
        Assert.IsNotNull(newBound);
    }

    [TestMethod]
    public void TheComparisonHelpersRefuseAMissingColumnOrTable()
    {
        var column = Column("CREATE TABLE public.t (a integer);", "a");
        var table = Build("CREATE TABLE public.t (a integer);").Tables["public.t"];

        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnDefinition.IsStorageChange(null!, column));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnDefinition.IsStorageChange(column, null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnDefinition.IsCompressionChange(null!, column));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnDefinition.IsCompressionChange(column, null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnDefinition.GetComparableGeneratedExpressions(null!, column));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnDefinition.GetComparableGeneratedExpressions(column, null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnDefinition.GetComparableDefaultExpressions(null!, column));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnDefinition.GetComparableDefaultExpressions(column, null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => TableDefinition.GetComparablePartitionBounds(null!, table));
        Assert.ThrowsExactly<ArgumentNullException>(() => TableDefinition.GetComparablePartitionBounds(table, null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ConstraintExclusionElementDefinition.FromNode(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ColumnTypeNormalizer.BuildComparableTypeSignature("integer", null!, 0, null));
        Assert.ThrowsExactly<ArgumentNullException>(() => new ColumnKeyLookup(null!));
    }

    [TestMethod]
    public void TheTypeSignatureSeparatesIntervalFieldsAndModifiers()
    {
        Assert.AreEqual("interval day to second", ColumnTypeNormalizer.BuildComparableTypeSignature("interval", [], 0, "DAY TO SECOND"));
        Assert.AreEqual("numeric(12,3)", ColumnTypeNormalizer.BuildComparableTypeSignature("numeric", ["12", "3"], 0, null));
        Assert.AreNotEqual(
            ColumnTypeNormalizer.BuildComparableTypeSignature("numeric", ["1", "23"], 0, null),
            ColumnTypeNormalizer.BuildComparableTypeSignature("numeric", ["12", "3"], 0, null));
    }

    [TestMethod]
    public void ANumericWithOnlyAPrecisionIsTheSameTypeAsOneWithScaleZero()
    {
        var model = Build("CREATE TABLE public.t (a numeric(5), b numeric(5, 0), c numeric(5, 1));");
        var columns = model.Tables["public.t"].Columns;

        Assert.AreEqual(columns[1].GetComparableTypeSignature(), columns[0].GetComparableTypeSignature());
        Assert.AreNotEqual(columns[2].GetComparableTypeSignature(), columns[0].GetComparableTypeSignature());
    }

    [TestMethod]
    public void NoTypeNormalizesToAnEmptyName()
    {
        Assert.AreEqual(string.Empty, ColumnTypeNormalizer.NormalizeBaseType(null));
        Assert.AreEqual(string.Empty, ColumnTypeNormalizer.BuildComparableTypeSignature(null, [], 0, null));
    }

    [TestMethod]
    public void ColumnCommentChangesAreListedInNameOrder()
    {
        var before = ColumnCommentMap.With(ColumnCommentMap.Empty, "c", "same");
        var after = ColumnCommentMap.With(ColumnCommentMap.With(ColumnCommentMap.With(before, "b", "one"), "a", "two"), "d", "three");

        var changes = ColumnCommentMap.Changes(before, after);

        CollectionAssert.AreEqual(new[] { "a", "b", "d" }, changes.Select(static change => change.Column).ToArray());
        CollectionAssert.AreEqual(new[] { "two", "one", "three" }, changes.Select(static change => change.Comment).ToArray());
    }

    [TestMethod]
    public void ColumnCommentsAreDescribedInNameOrderSeparatedBySemicolons()
    {
        var comments = ColumnCommentMap.With(ColumnCommentMap.With(ColumnCommentMap.Empty, "b", "y"), "a", "x");

        Assert.AreEqual("a: 'x'; b: 'y'", ColumnCommentMap.Describe(comments));
    }

    private static ColumnDefinition Column(string sql, string name)
        => Build(sql).Tables.Values.SelectMany(static table => table.Columns).Single(column => column.Name == name);

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

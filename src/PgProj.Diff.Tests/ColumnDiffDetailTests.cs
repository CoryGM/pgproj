using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: each detail a column's modification records, checked on its own, with the values it shows, and the conditions that decide when a NOT NULL's
/// <c>NO INHERIT</c> and comment and a generated column's kind are compared. Found by mutation testing of <see cref="DiffEngine"/>'s column details.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ColumnDiffDetailTests
{
    [TestMethod]
    public void AChangedTypeIsAlsoAChangeToTheTypeAsWritten()
    {
        var detail = Detail("b integer", "b bigint", nameof(ColumnDefinition.RawType));

        Assert.AreEqual("int4", detail.OldValue);
        Assert.AreEqual("int8", detail.NewValue);
    }

    [TestMethod]
    public void AColumnBecomingNotNullWithACommentedConstraintCarriesTheComment()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer);");
        var newModel = Build("CREATE TABLE public.t (a integer, b integer CONSTRAINT b_nn NOT NULL); COMMENT ON CONSTRAINT b_nn ON public.t IS 'b is required';");

        var detail = ColumnChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ColumnDefinition.NotNullComment));

        Assert.IsNull(detail.OldValue);
        Assert.AreEqual("b is required", detail.NewValue);
    }

    [TestMethod]
    public void AColumnStayingNullableCarriesNoNotNullComment()
    {
        // A comment stated for a NOT NULL the column does not have is no change to compare (the column stays nullable on both sides).
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer);");
        var newModel = WithColumn(Build("CREATE TABLE public.t (a integer, b integer);"), static column => column with { NotNullCommentStated = true, NotNullComment = "x" });

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedColumns);
    }

    [TestMethod]
    public void AColumnBecomingNullableCarriesNoNotNullComment()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer CONSTRAINT b_nn NOT NULL); COMMENT ON CONSTRAINT b_nn ON public.t IS 'b is required';");
        var newModel = WithColumn(Build("CREATE TABLE public.t (a integer, b integer);"), static column => column with { NotNullCommentStated = true, NotNullComment = "x" });

        var change = ColumnChange(oldModel, newModel);

        Assert.IsFalse(change.Details.Any(static detail => detail.PropertyName == nameof(ColumnDefinition.NotNullComment)));
    }

    [TestMethod]
    public void NoInheritOnANotNullIsComparedWhenNeitherColumnIsInherited()
    {
        var detail = Detail("b integer NOT NULL", "b integer NOT NULL NO INHERIT", nameof(ColumnDefinition.NotNullNoInherit));

        Assert.AreEqual(bool.FalseString, detail.OldValue);
        Assert.AreEqual(bool.TrueString, detail.NewValue);
    }

    [TestMethod]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void NoInheritOnANotNullIsNotComparedOnAnInheritedColumn(bool oldInherited, bool newInherited)
    {
        var oldModel = WithColumn(Build("CREATE TABLE public.t (a integer, b integer NOT NULL);"), column => oldInherited ? column with { InheritedFromTable = "public.parent" } : column);
        var newModel = WithColumn(Build("CREATE TABLE public.t (a integer, b integer NOT NULL NO INHERIT);"), column => newInherited ? column with { InheritedFromTable = "public.parent" } : column);

        var details = new DiffEngine().Execute(oldModel, newModel).ModifiedColumns.SelectMany(static change => change.Details);

        Assert.IsFalse(details.Any(static detail => detail.PropertyName == nameof(ColumnDefinition.NotNullNoInherit)));
    }

    [TestMethod]
    public void NoInheritIsNotComparedWhenOneSideIsNullable()
    {
        var oldModel = WithColumn(Build("CREATE TABLE public.t (a integer, b integer);"), static column => column with { NotNullNoInherit = true });
        var newModel = Build("CREATE TABLE public.t (a integer, b integer NOT NULL);");

        var change = ColumnChange(oldModel, newModel);

        Assert.IsFalse(change.Details.Any(static detail => detail.PropertyName == nameof(ColumnDefinition.NotNullNoInherit)));
    }

    [TestMethod]
    public void AColumnThatStopsBeingGeneratedSaysSoAndNotWhichKind()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b integer GENERATED ALWAYS AS (a + 1) VIRTUAL);");
        var newModel = Build("CREATE TABLE public.t (a integer, b integer);");

        var change = ColumnChange(oldModel, newModel);

        var generated = change.Details.Single(static detail => detail.PropertyName == nameof(ColumnDefinition.IsGenerated));
        Assert.AreEqual(bool.TrueString, generated.OldValue);
        Assert.AreEqual(bool.FalseString, generated.NewValue);
        Assert.IsFalse(change.Details.Any(static detail => detail.PropertyName == nameof(ColumnDefinition.IsVirtual)));
    }

    [TestMethod]
    public void AChangedStorageIsRecorded()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b text); ALTER TABLE public.t ALTER COLUMN b SET STORAGE MAIN;");
        var newModel = Build("CREATE TABLE public.t (a integer, b text); ALTER TABLE public.t ALTER COLUMN b SET STORAGE EXTERNAL;");

        var detail = ColumnChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ColumnDefinition.Storage));

        StringAssert.Contains(detail.OldValue, "MAIN", StringComparison.OrdinalIgnoreCase);
        StringAssert.Contains(detail.NewValue, "EXTERNAL", StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public void ACompressionStatedOverNoneShowsTheDefault()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b text);");
        var newModel = Build("CREATE TABLE public.t (a integer, b text); ALTER TABLE public.t ALTER COLUMN b SET COMPRESSION lz4;");

        var detail = ColumnChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ColumnDefinition.Compression));

        Assert.AreEqual("default", detail.OldValue);
        Assert.AreEqual("lz4", detail.NewValue);
    }

    [TestMethod]
    public void AChangedCompressionShowsTheOldOne()
    {
        var oldModel = Build("CREATE TABLE public.t (a integer, b text); ALTER TABLE public.t ALTER COLUMN b SET COMPRESSION pglz;");
        var newModel = Build("CREATE TABLE public.t (a integer, b text); ALTER TABLE public.t ALTER COLUMN b SET COMPRESSION lz4;");

        var detail = ColumnChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ColumnDefinition.Compression));

        Assert.AreEqual("pglz", detail.OldValue);
        Assert.AreEqual("lz4", detail.NewValue);
    }

    [TestMethod]
    public void AForeignColumnsOptionsAreShownInFull()
    {
        const string server = "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w;";
        var oldModel = Build(server + "CREATE FOREIGN TABLE public.t (a integer, b integer OPTIONS (column_name 'x', note 'n')) SERVER s;");
        var newModel = Build(server + "CREATE FOREIGN TABLE public.t (a integer, b integer OPTIONS (column_name 'y', note 'n')) SERVER s;");

        var detail = ColumnChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ColumnDefinition.ForeignOptions));

        Assert.AreEqual("column_name=x, note=n", detail.OldValue);
        Assert.AreEqual("column_name=y, note=n", detail.NewValue);
    }

    [TestMethod]
    public void ChangedStorageParametersAreRecorded()
    {
        var oldModel = WithColumn(Build("CREATE TABLE public.t (a integer, b integer);"), static column => column with { StorageParameters = new Dictionary<string, string> { ["n_distinct"] = "100" } });
        var newModel = WithColumn(Build("CREATE TABLE public.t (a integer, b integer);"), static column => column with { StorageParameters = new Dictionary<string, string> { ["n_distinct"] = "200" } });

        var detail = ColumnChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == nameof(ColumnDefinition.StorageParameters));

        StringAssert.Contains(detail.OldValue, "100");
        StringAssert.Contains(detail.NewValue, "200");
    }

    private static ModificationDetail Detail(string oldColumn, string newColumn, string propertyName)
        => ColumnChange(Build($"CREATE TABLE public.t (a integer, {oldColumn});"), Build($"CREATE TABLE public.t (a integer, {newColumn});"))
            .Details.Single(detail => detail.PropertyName == propertyName);

    private static SemanticObjectModification<ColumnDefinition> ColumnChange(DatabaseModel oldModel, DatabaseModel newModel)
        => new DiffEngine().Execute(oldModel, newModel).ModifiedColumns.Single(static change => change.NewNode.Name == "b");

    /// <summary>The model with its column <c>b</c> changed by <paramref name="change"/>.</summary>
    private static DatabaseModel WithColumn(DatabaseModel model, Func<ColumnDefinition, ColumnDefinition> change)
    {
        model.Tables = model.Tables.ToDictionary(
            static entry => entry.Key,
            entry => entry.Value with { Columns = [.. entry.Value.Columns.Select(column => column.Name == "b" ? change(column) : column)] },
            StringComparer.OrdinalIgnoreCase);
        return model;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

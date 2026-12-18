using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: the text of a detail: a table's modified columns by name in order, a CHECK's referenced functions as written, and a column's storage parameters as
/// <c>name=value</c> pairs in name order.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DetailValueTextDiffTests
{
    [TestMethod]
    public void ATablesModifiedColumnsAreListedInNameOrder()
    {
        var detail = new DiffEngine().Diff(Build("CREATE TABLE public.t (b int, a int);"), Build("CREATE TABLE public.t (b bigint, a bigint);"))
            .Modified.Single(static change => change.NodeId == "public.t").Details.Single();

        Assert.AreEqual("ModifiedColumns", detail.PropertyName);
        Assert.IsNull(detail.OldValue);
        Assert.AreEqual("a, b", detail.NewValue);
    }

    [TestMethod]
    public void ACheckReferencingAnotherFunctionReportsItsFunctions()
    {
        const string Functions = "CREATE FUNCTION public.f1(int) RETURNS boolean LANGUAGE sql AS $$ SELECT true $$; CREATE FUNCTION public.f2(int) RETURNS boolean LANGUAGE sql AS $$ SELECT true $$; ";
        var details = new DiffEngine().Diff(
            Build(Functions + "CREATE TABLE public.t (a int, CONSTRAINT c CHECK (public.f1(a)));"),
            Build(Functions + "CREATE TABLE public.t (a int, CONSTRAINT c CHECK (public.f2(a)));")).Modified.Single(static change => change.NodeId == "public.t.c").Details;

        var functions = details.Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.ReferencedFunctions));
        StringAssert.Contains(functions.OldValue, "f1");
        StringAssert.Contains(functions.NewValue, "f2");
    }

    [TestMethod]
    public void AColumnsStorageParametersAreShownInNameOrder()
    {
        const string Sql = "CREATE TABLE public.t (a int);";
        var oldModel = WithParameters(Build(Sql), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["n_distinct"] = "5" });
        var newModel = WithParameters(Build(Sql), new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["n_distinct_inherited"] = "3", ["n_distinct"] = "10" });

        var detail = new DiffEngine().Diff(oldModel, newModel).Modified.Single(static change => change.NodeId == "public.t.a").Details.Single();

        Assert.AreEqual(nameof(ColumnDefinition.StorageParameters), detail.PropertyName);
        Assert.AreEqual("n_distinct=5", detail.OldValue);
        Assert.AreEqual("n_distinct=10, n_distinct_inherited=3", detail.NewValue);
    }

    [TestMethod]
    public void NoStorageParametersAndAnEmptySetAreTheSame()
    {
        const string Sql = "CREATE TABLE public.t (a int);";

        Assert.IsEmpty(new DiffEngine().Diff(Build(Sql), WithParameters(Build(Sql), new Dictionary<string, string>())).Modified);
    }

    private static DatabaseModel WithParameters(DatabaseModel model, IDictionary<string, string> parameters)
    {
        model.Tables = model.Tables.ToDictionary(
            static pair => pair.Key,
            pair => pair.Value with { Columns = pair.Value.Columns.Select(column => column with { StorageParameters = parameters }).ToArray() },
            SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: which indexes belong to a table or a materialized view: one in the relation's schema, with no schema taken as <c>public</c> (G-89), whose table is named
/// by its key or by its name; an index on a table is never a materialized view's.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class IndexOwnershipDiffTests
{
    private const string Table = "CREATE TABLE public.t (a int); CREATE INDEX i ON public.t (a);";

    [TestMethod]
    public void AnIndexOnATableIsNotAMaterializedViewsToo()
    {
        var result = new DiffEngine().Diff(Build(Table), Build(Table + " CREATE MATERIALIZED VIEW public.mv AS SELECT 1 AS a;"));

        Assert.AreEqual("public.mv", result.Added.Single().NodeId);
        Assert.IsEmpty(result.Removed);
        Assert.IsEmpty(result.Modified);
    }

    [TestMethod]
    public void AnIndexWithoutASchemaIsTakenAsPublicsForATable()
    {
        var result = new DiffEngine().Diff(Build(Table), WithIndex(Build(Table), static index => index with { SchemaName = null }));

        Assert.AreEqual(0, result.Added.Count + result.Removed.Count + result.Modified.Count, Describe(result));
    }

    [TestMethod]
    public void AnIndexWithoutASchemaIsTakenAsPublicsForAMaterializedView()
    {
        const string View = "CREATE MATERIALIZED VIEW public.mv AS SELECT 1 AS a; CREATE INDEX i ON public.mv (a);";

        var result = new DiffEngine().Diff(Build(View), WithIndex(Build(View), static index => index with { SchemaName = null }));

        Assert.AreEqual(0, result.Added.Count + result.Removed.Count + result.Modified.Count, Describe(result));
    }

    [TestMethod]
    public void AnIndexOnATableWithoutASchemaIsFound()
    {
        static DatabaseModel Unqualified(DatabaseModel model)
        {
            model.Tables = model.Tables.ToDictionary(static pair => pair.Key, static pair => pair.Value with { SchemaName = null }, SqlIdentifiers.NameComparer);
            return model;
        }

        var result = new DiffEngine().Execute(Unqualified(Build(Table)), Unqualified(Build("CREATE TABLE public.t (a int);")));

        Assert.AreEqual("public.i", result.RemovedIndexes.Single().Key);
    }

    [TestMethod]
    public void AnIndexOnAMaterializedViewWithoutASchemaIsFound()
    {
        const string View = "CREATE MATERIALIZED VIEW public.mv AS SELECT 1 AS a; CREATE INDEX i ON public.mv (a);";
        static DatabaseModel Unqualified(DatabaseModel model)
        {
            model.Views = model.Views.ToDictionary(static pair => pair.Key, static pair => pair.Value with { SchemaName = null }, SqlIdentifiers.NameComparer);
            return model;
        }

        var result = new DiffEngine().Execute(Unqualified(Build(View)), Unqualified(Build("CREATE MATERIALIZED VIEW public.mv AS SELECT 1 AS a;")));

        Assert.AreEqual("public.i", result.RemovedIndexes.Single().Key);
    }

    [TestMethod]
    public void AnIndexNamingItsTableByKeyBelongsToIt()
    {
        var result = new DiffEngine().Diff(Build(Table), WithIndex(Build(Table), static index => index with { TableName = "public.t" }));

        Assert.AreEqual(0, result.Added.Count + result.Removed.Count + result.Modified.Count, Describe(result));
    }

    [TestMethod]
    public void AnIndexOnATableOfTheSameNameInAnotherSchemaDoesNotBelong()
    {
        const string Both = "CREATE SCHEMA other; CREATE TABLE public.t (a int); CREATE TABLE other.t (a int); CREATE INDEX i ON public.t (a);";

        var result = new DiffEngine().Diff(Build(Both), WithIndex(Build(Both), static index => index with { SchemaName = "other", Key = "other.i" }));

        Assert.IsTrue(result.Removed.Any(static change => change.NodeId == "public.i"), Describe(result));
    }

    [TestMethod]
    public void AnIndexWithoutATableBelongsToNone()
    {
        var model = Build(Table);
        model.Indexes = model.Indexes.Values.Append(model.Indexes.Values.Single() with { Key = "public.orphan", Name = "orphan", TableName = null })
            .ToDictionary(static index => index.Key, SqlIdentifiers.NameComparer);

        var result = new DiffEngine().Execute(Build(Table), model);

        Assert.IsEmpty(result.AddedIndexes);
        Assert.IsEmpty(result.Diagnostics);
    }

    private static DatabaseModel WithIndex(DatabaseModel model, Func<IndexDefinition, IndexDefinition> change)
    {
        model.Indexes = model.Indexes.Values.Select(change).ToDictionary(static index => index.Key, SqlIdentifiers.NameComparer);
        return model;
    }

    private static string Describe(ChangeSet result)
        => string.Join("; ", result.Added.Select(static c => "+" + c.NodeId).Concat(result.Removed.Select(static c => "-" + c.NodeId)).Concat(result.Modified.Select(static c => "~" + c.NodeId)));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

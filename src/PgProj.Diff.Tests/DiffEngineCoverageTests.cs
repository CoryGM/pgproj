using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: behaviour of the diff engine no other test pinned. A column renamed from one the database still has under both names is compared under its own name; one
/// renamed from a column the database lacks is added. A foreign-data wrapper removed or changed is reported by <see cref="DiffEngine.Diff"/>. A declared
/// <c>information_schema</c> is never added. An extension whose requirement the database does not list is kept.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DiffEngineCoverageTests
{
    [TestMethod]
    public void AColumnRenamedFromOneThatStillExistsIsNotPairedWithIt()
    {
        var live = Build("CREATE TABLE public.t (a integer, b integer);");
        var project = RenamedFrom(Build("CREATE TABLE public.t (b integer);"), "b", "a");

        var result = new DiffEngine().Execute(live, project);

        Assert.AreEqual("a", result.RemovedColumns.Single().Name);
        Assert.IsEmpty(result.AddedColumns);
        Assert.IsEmpty(result.ModifiedColumns);
    }

    [TestMethod]
    public void AColumnRenamedFromOneTheDatabaseLacksIsAdded()
    {
        var live = Build("CREATE TABLE public.t (a integer);");
        var project = RenamedFrom(Build("CREATE TABLE public.t (a integer, b integer);"), "b", "x");

        var result = new DiffEngine().Execute(live, project);

        Assert.AreEqual("b", result.AddedColumns.Single().Name);
        Assert.IsEmpty(result.ModifiedColumns);
    }

    [TestMethod]
    public void ARemovedOrChangedForeignDataWrapperIsReported()
    {
        const string Wrapper = "CREATE FOREIGN DATA WRAPPER w OPTIONS (debug 'true');";

        var removed = new DiffEngine().Diff(Build(Wrapper), Build(""));
        Assert.AreEqual(ChangeNodeKind.ForeignDataWrapper, removed.Removed.Single().NodeKind);

        var changed = new DiffEngine().Diff(Build(Wrapper), Build(Wrapper.Replace("'true'", "'false'", StringComparison.Ordinal)));
        Assert.AreEqual(ChangeNodeKind.ForeignDataWrapper, changed.Modified.Single().NodeKind);
    }

    [TestMethod]
    [DataRow("information_schema")]
    [DataRow("public")]
    [DataRow("pg_temp_x")]
    public void ASchemaEveryDatabaseHasIsNeverAdded(string schema)
    {
        var changes = new DiffEngine().Diff(Build(""), Build($"CREATE SCHEMA {schema};"));

        Assert.IsEmpty(changes.Added);
    }

    [TestMethod]
    public void AnExtensionWhoseRequirementTheDatabaseDoesNotListIsKept()
    {
        var live = Build("CREATE EXTENSION earthdistance;");
        var key = ExtensionKeys.Create("earthdistance");
        live.Types = live.Types.ToDictionary(static pair => pair.Key, static pair => pair.Value);
        ((Dictionary<string, TypeDefinition>)live.Types)[key] = live.Types[key] with { ExtensionRequires = [ExtensionKeys.Create("cube")] };

        var changes = new DiffEngine().Diff(live, Build("CREATE EXTENSION earthdistance;"));

        Assert.AreEqual(0, changes.Added.Count + changes.Removed.Count + changes.Modified.Count);
    }

    [TestMethod]
    public void GrantsAreReportedInTheOrderOfTheirKeys()
    {
        // The script lists independent grants in the order of the changes, so the order is part of a stable output.
        const string Table = "CREATE TABLE public.t (a integer);";
        var grants = Build(Table + "GRANT SELECT ON public.t TO zed; GRANT SELECT ON public.t TO amy;");

        var added = new DiffEngine().Diff(Build(Table), grants).Added.Select(static change => change.NodeId).ToArray();
        var removed = new DiffEngine().Diff(grants, Build(Table)).Removed.Select(static change => change.NodeId).ToArray();

        Assert.HasCount(2, added);
        CollectionAssert.AreEqual(added.Order(StringComparer.Ordinal).ToArray(), added);
        CollectionAssert.AreEqual(added, removed);
        Assert.IsGreaterThan(0, string.CompareOrdinal(grants.Grants.Keys.First(), grants.Grants.Keys.Last()), "The model holds the grants as written, against the keys' order.");
    }

    private static DatabaseModel RenamedFrom(DatabaseModel model, string column, string renamedFrom)
        => model with
        {
            Tables = model.Tables.ToDictionary(
                static pair => pair.Key,
                pair => pair.Value with { Columns = [.. pair.Value.Columns.Select(c => c.Name == column ? c with { RenamedFrom = renamedFrom } : c)] },
                SqlIdentifiers.NameComparer),
        };

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

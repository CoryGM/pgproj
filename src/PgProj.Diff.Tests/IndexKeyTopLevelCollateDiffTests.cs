using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-351: PostgreSQL strips a top-level <c>COLLATE</c> from an index key's expression into the key's collation, so <c>(name COLLATE "C")</c> is the column key
/// <c>name COLLATE "C"</c> (the form the live index is read back in) and <c>(lower(name) COLLATE "C")</c> is <c>lower(name) COLLATE "C"</c>; an outer
/// <c>COLLATE</c> wins over an inner one. Another collation, or another column or expression under it, is still a change.
/// </summary>
[TestClass]
public sealed class IndexKeyTopLevelCollateDiffTests
{
    private const string Table = "CREATE TABLE public.team (id uuid PRIMARY KEY, name text NOT NULL, other text, archived_utc timestamptz NULL);\n";

    [TestMethod]
    [DataRow("((name COLLATE \"und-x-icu\"), id) WHERE archived_utc IS NULL", "(name COLLATE \"und-x-icu\", id) WHERE archived_utc IS NULL")]
    [DataRow("((name COLLATE \"C\"))", "(name COLLATE \"C\")")]
    [DataRow("((  name   COLLATE \"C\" ))", "(name COLLATE \"C\")")]
    [DataRow("(((name COLLATE \"C\")))", "(name COLLATE \"C\")")]
    [DataRow("((name COLLATE \"C\") COLLATE \"POSIX\")", "(name COLLATE \"POSIX\")")]
    [DataRow("((name COLLATE \"C\" COLLATE \"POSIX\"))", "(name COLLATE \"POSIX\")")]
    [DataRow("((lower(name) COLLATE \"C\"))", "(lower(name) COLLATE \"C\")")]
    [DataRow("((lower(name) COLLATE \"C\") DESC NULLS LAST)", "(lower(name) COLLATE \"C\" DESC NULLS LAST)")]
    public void AKeyWithATopLevelCollateIsTheKeyPostgreSqlStores(string written, string stored)
    {
        var project = Build(Table + $"CREATE INDEX team_idx ON public.team {written};");
        var live = Build(Table + $"CREATE INDEX team_idx ON public.team {stored};");

        Assert.IsEmpty(Index(new DiffEngine().Diff(live, project)));
        Assert.IsEmpty(Index(new DiffEngine().Diff(project, live)));
        Assert.IsEmpty(Index(new DiffEngine().Diff(project, project)));
    }

    [TestMethod]
    public void TheRenderedExpressionAndTheCollationTogetherAreTheSameKey()
    {
        // pg_get_indexdef(index, 1, true) leaves the collation out: both sides render lower(name), and the collation is compared on its own.
        var project = Rendered(Build(Table + "CREATE INDEX team_idx ON public.team ((lower(name) COLLATE \"C\"));"), "lower(name)");
        var live = Rendered(Build(Table + "CREATE INDEX team_idx ON public.team (lower(name) COLLATE \"C\");"), "lower(name)");

        Assert.IsEmpty(Index(new DiffEngine().Diff(live, project)));
    }

    [TestMethod]
    public void ACollatedColumnKeyBesideARenderedExpressionKeyIsTheSameIndex()
    {
        // Both sides have renderings (the index has an expression key); the first key is an expression in the project and a column in the database.
        var project = Rendered(Build(Table + "CREATE INDEX team_idx ON public.team ((name COLLATE \"C\"), lower(other));"), "name", "lower(other)");
        var live = Rendered(Build(Table + "CREATE INDEX team_idx ON public.team (name COLLATE \"C\", lower(other));"), "name", "lower(other)");
        var changed = Rendered(Build(Table + "CREATE INDEX team_idx ON public.team ((name COLLATE \"POSIX\"), lower(other));"), "name", "lower(other)");

        Assert.IsEmpty(Index(new DiffEngine().Diff(live, project)));
        Assert.HasCount(1, Index(new DiffEngine().Diff(live, changed)));
    }

    [TestMethod]
    [DataRow("((name COLLATE \"POSIX\"))", "(name COLLATE \"C\")")]
    [DataRow("((name COLLATE \"C\"))", "(name)")]
    [DataRow("((name COLLATE \"C\"))", "(other COLLATE \"C\")")]
    [DataRow("((name COLLATE \"C\") COLLATE \"POSIX\")", "(name COLLATE \"C\")")]
    [DataRow("((lower(name) COLLATE \"POSIX\"))", "(lower(name) COLLATE \"C\")")]
    [DataRow("((lower(name) COLLATE \"C\"))", "(lower(name))")]
    [DataRow("((upper(name) COLLATE \"C\"))", "(lower(name) COLLATE \"C\")")]
    [DataRow("((name COLLATE \"C\"))", "(lower(name) COLLATE \"C\")")]
    public void AnotherCollationColumnOrExpressionIsStillAChange(string written, string stored)
    {
        var project = Build(Table + $"CREATE INDEX team_idx ON public.team {written};");
        var live = Build(Table + $"CREATE INDEX team_idx ON public.team {stored};");

        var change = Index(new DiffEngine().Diff(live, project)).Single();
        Assert.IsTrue(change.Details.Any(static detail => detail.PropertyName == nameof(IndexDefinition.KeyElements)), string.Join(", ", change.Details.Select(static detail => detail.PropertyName)));
    }

    [TestMethod]
    public void AnotherCollationIsAChangeWhenBothExpressionsRenderAlike()
    {
        var project = Rendered(Build(Table + "CREATE INDEX team_idx ON public.team ((lower(name) COLLATE \"POSIX\"));"), "lower(name)");
        var live = Rendered(Build(Table + "CREATE INDEX team_idx ON public.team (lower(name) COLLATE \"C\");"), "lower(name)");

        Assert.HasCount(1, Index(new DiffEngine().Diff(live, project)));
    }

    [TestMethod]
    public void TheColumnsOwnCollationIsLeftOutAsForAColumnKey()
    {
        // G-155: a key's COLLATE that equals its column's is not printed by PostgreSQL, so the live index has none.
        const string collatedTable = "CREATE TABLE public.team (id uuid, name text COLLATE \"C\");\n";
        var project = Build(collatedTable + "CREATE INDEX team_idx ON public.team ((name COLLATE \"C\"));");
        var live = Build(collatedTable + "CREATE INDEX team_idx ON public.team (name);");

        Assert.IsEmpty(Index(new DiffEngine().Diff(live, project)));
    }

    [TestMethod]
    public void TheKeyColumnsCountTheColumnUnderTheCollate()
    {
        var project = Build(Table + "CREATE INDEX team_idx ON public.team ((name COLLATE \"C\"), id);");
        var reordered = Build(Table + "CREATE INDEX team_idx ON public.team (id, name COLLATE \"C\");");

        var change = Index(new DiffEngine().Diff(reordered, project)).Single();
        Assert.IsTrue(change.Details.Any(static detail => detail.PropertyName == nameof(IndexDefinition.KeyColumns)), "Key order is semantic.");
    }

    // A changed index is listed under its table too; these are the index's own changes.
    private static ModifiedChange[] Index(ChangeSet changes) => [.. changes.Modified.Where(static change => change.NodeKind == ChangeNodeKind.Index)];

    private static DatabaseModel Rendered(DatabaseModel model, params string?[] keys)
    {
        model.Indexes = model.Indexes.ToDictionary(static pair => pair.Key, pair => pair.Value with { ServerRenderedKeys = keys }, PgProj.Parser.SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-365: a partition key written as an expression is compared as PostgreSQL stores it. With the server's rendering of both keys
/// (<see cref="TableDefinition.ServerRenderedPartitionKey"/>) the renderings decide; without one, each expression's canonical tree does, so the parentheses
/// <c>pg_get_partkeydef</c> adds or drops, the case of a function name, spacing, and the <c>::text</c> or <c>::regconfig</c> it gives a string constant are no
/// change. A different expression still is, both ways.
/// </summary>
[TestClass]
public sealed class PartitionKeyExpressionDiffTests
{
    private const string Prelude = "CREATE SCHEMA app; CREATE OPERATOR app.=== (LEFTARG = integer, RIGHTARG = integer, FUNCTION = int4eq);";

    [TestMethod]
    // As written in the project, then as pg_get_partkeydef prints it.
    [DataRow("LIST ((lower(name)))", "LIST (lower(name))")]
    [DataRow("LIST (LOWER(name))", "LIST (lower(name))")]
    [DataRow("RANGE (date_trunc('month', ts))", "RANGE (date_trunc('month'::text, ts))")]
    [DataRow("LIST ((id+1))", "LIST (((id + 1)))")]
    [DataRow("LIST ((id+1))", "LIST ((id + 1))")]
    [DataRow("LIST ((id OPERATOR(app.===) 1))", "LIST ((id OPERATOR(app.===) 1))")]
    [DataRow("LIST ((id OPERATOR(app.===) 1))", "LIST (((id OPERATOR(app.===) 1)))")]
    [DataRow("LIST ((to_tsvector('english', name)))", "LIST (to_tsvector('english'::regconfig, name))")]
    [DataRow("LIST ((to_tsvector('english'::regconfig, name)))", "LIST (to_tsvector('english'::regconfig, name))")]
    [DataRow("RANGE (id, (lower(name)))", "RANGE (id, lower(name))")]
    public void AKeyWrittenAnotherWayIsNoChangeWithoutARendering(string project, string live)
    {
        var diff = new DiffEngine().Diff(Build(live), Build(project));

        Assert.AreEqual(0, diff.Added.Count + diff.Removed.Count + diff.Modified.Count, string.Join("; ", diff.Modified.SelectMany(static change => change.Details).Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}")));
    }

    [TestMethod]
    [DataRow("LIST ((lower(name)))", "LIST (upper(name))")]
    [DataRow("LIST ((id+1))", "LIST ((id + 2))")]
    [DataRow("LIST ((id-1))", "LIST ((1 - id))")]
    [DataRow("RANGE (date_trunc('month', ts))", "RANGE (date_trunc('year'::text, ts))")]
    [DataRow("LIST ((to_tsvector('english', name)))", "LIST (to_tsvector('simple'::regconfig, name))")]
    [DataRow("LIST ((id OPERATOR(app.===) 1))", "LIST ((id OPERATOR(app.===) 2))")]
    [DataRow("RANGE (id, (lower(name)))", "RANGE ((lower(name)), id)")]
    [DataRow("LIST ((lower(name)))", "LIST (name)")]
    public void ADifferentKeyIsAChangeBothWaysWithoutARendering(string project, string live)
    {
        AssertKeyChanged(new DiffEngine().Diff(Build(live), Build(project)));
        AssertKeyChanged(new DiffEngine().Diff(Build(project), Build(live)));
    }

    [TestMethod]
    public void TheSameRenderingIsNoChangeWhateverTheWrittenKeys()
    {
        // The canonical forms differ (a cast the canonical form keeps), the server's renderings do not.
        var live = WithRendering(Build("LIST (((id)::bigint + 1))"), "LIST (((id)::bigint + 1))");
        var project = WithRendering(Build("LIST ((id::int8 + 1))"), "LIST (((id)::bigint + 1))");

        var diff = new DiffEngine().Diff(live, project);

        Assert.AreEqual(0, diff.Added.Count + diff.Removed.Count + diff.Modified.Count);
    }

    [TestMethod]
    public void ADifferentRenderingIsAChangeShowingTheKeysAsWritten()
    {
        var live = WithRendering(Build("LIST (lower(name))"), "LIST (lower(name))");
        var project = WithRendering(Build("LIST ((lower(name)))"), "LIST (lower((name)::text))");

        var detail = AssertKeyChanged(new DiffEngine().Diff(live, project));

        Assert.AreEqual("lower(name)", detail.OldValue);
        Assert.AreEqual("(lower(name))", detail.NewValue);
    }

    [TestMethod]
    public void ARenderingOnOneSideOnlyFallsBackToTheCanonicalForm()
    {
        var live = WithRendering(Build("LIST (lower(name))"), "LIST (lower(name))");

        var same = new DiffEngine().Diff(live, Build("LIST ((LOWER(name)))"));
        Assert.AreEqual(0, same.Modified.Count);
        AssertKeyChanged(new DiffEngine().Diff(live, Build("LIST ((upper(name)))")));
    }

    [TestMethod]
    public void AKeyColumnsCollationIsStillComparedBesideTheRendering()
    {
        // A column key carries its collation outside the expression; with renderings on both sides, those decide too.
        var live = WithRendering(Build("LIST (name COLLATE \"C\")"), "LIST (name COLLATE \"C\")");
        var project = WithRendering(Build("LIST (name COLLATE \"POSIX\")"), "LIST (name COLLATE \"POSIX\")");

        AssertKeyChanged(new DiffEngine().Diff(live, project));
    }

    private static ModificationDetail AssertKeyChanged(ChangeSet diff)
    {
        Assert.HasCount(1, diff.Modified, "the table should be modified");
        return diff.Modified.Single().Details.Single(static detail => detail.PropertyName == nameof(TableDefinition.PartitionKeyElements));
    }

    private static DatabaseModel Build(string key)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Prelude + $" CREATE TABLE app.p (id integer, name text, ts timestamp) PARTITION BY {key};")]);

    private static DatabaseModel WithRendering(DatabaseModel model, string rendering)
    {
        model.Tables = model.Tables.ToDictionary(static entry => entry.Key, entry => entry.Value.Name == "p" ? entry.Value with { ServerRenderedPartitionKey = rendering } : entry.Value, SqlIdentifiers.NameComparer);
        return model;
    }
}

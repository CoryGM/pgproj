using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core.Tests;

/// <summary>
/// G-365: the parts of <see cref="ServerPartitionKeyRenderer"/> that need no server: the guard that keeps anything but a partition key out of
/// <c>CREATE TEMPORARY TABLE ... PARTITION BY</c>, the key's SQL, and attaching a live table's own rendering. The server round trip is covered by
/// <c>PgProj.Integration.Tests/PartitionKeyExpressionEndToEndTests</c>.
/// </summary>
[TestClass]
public sealed class ServerPartitionKeyRendererTests
{
    [TestMethod]
    [DataRow("LIST", "(lower(name))", 1)]
    [DataRow("RANGE", "id, (id + 1) COLLATE \"C\"", 2)]
    [DataRow("HASH", "(id OPERATOR(app.===) 1) int4_ops", 1)]
    public void APartitionKeyIsAccepted(string strategy, string key, int count)
        => Assert.IsTrue(new ServerPartitionKeyRenderer(new PgQueryParser()).IsPartitionKey(strategy, key, count));

    [TestMethod]
    [DataRow("LIST", "(lower(name))); DROP TABLE app.p; SELECT (1", 1)]
    [DataRow("LIST", "(lower(name)", 1)]
    [DataRow("LIST", "id, name", 1)]
    [DataRow("LIST", "", 0)]
    [DataRow("LIST; DROP TABLE app.p; --", "id", 1)]
    public void AnythingButAPartitionKeyIsRejectedBeforeReachingTheServer(string strategy, string key, int count)
        => Assert.IsFalse(new ServerPartitionKeyRenderer(new PgQueryParser()).IsPartitionKey(strategy, key, count));

    [TestMethod]
    public void TheKeyIsWrittenWithItsColumnsQuotedWhereNeededAndItsExpressionsAsWritten()
    {
        var model = Build("CREATE TABLE app.p (id int, name text, \"Code\" text) PARTITION BY RANGE (\"Code\", name COLLATE \"C\" text_pattern_ops, (lower(name)));");

        Assert.AreEqual("\"Code\", name COLLATE \"C\" \"text_pattern_ops\", (lower(name))", ServerPartitionKeyRenderer.KeySql(model.Tables["app.p"]));
    }

    [TestMethod]
    public void EachLivePartitionedTableGetsItsOwnKeyBySchemaAndName()
    {
        var model = Build("""
            CREATE TABLE app.p (id int, name text) PARTITION BY LIST ((lower(name)));
            CREATE TABLE app.q (id int) PARTITION BY RANGE (id);
            CREATE TABLE app.plain (id int);
            """);

        ServerPartitionKeyRenderer.AttachLiveRenderings(model,
        [
            new LiveTableSnapshot("app", "p", [], PartitionKeyDef: "LIST (lower(name))"),
            new LiveTableSnapshot("app", "q", [], PartitionKeyDef: "RANGE (id)"),
            new LiveTableSnapshot("app", "plain", []),
        ]);

        Assert.AreEqual("LIST (lower(name))", model.Tables["app.p"].ServerRenderedPartitionKey);
        Assert.AreEqual("RANGE (id)", model.Tables["app.q"].ServerRenderedPartitionKey);
        Assert.IsNull(model.Tables["app.plain"].ServerRenderedPartitionKey);
    }

    private static DatabaseModel Build(string sql)
        => new SemanticBuilder().Build([new PgQueryParser().Parse("CREATE SCHEMA app;\n" + sql)]);
}

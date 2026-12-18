using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: each part of a foreign-data wrapper and a foreign server is a change on its own, and a project's <c>FOR CURRENT_USER</c> mapping is the connected role's
/// only when there is a connected role, without moving the mappings of other roles; found by mutation testing.
/// </summary>
[TestClass]
public sealed class ForeignDataDetailDiffTests
{
    private const string Functions = """
        CREATE FUNCTION public.h() RETURNS fdw_handler LANGUAGE c AS 'x', 'h';
        CREATE FUNCTION public.h2() RETURNS fdw_handler LANGUAGE c AS 'x', 'h2';
        CREATE FUNCTION public.v(text[], oid) RETURNS void LANGUAGE c AS 'x', 'v';
        CREATE FUNCTION public.v2(text[], oid) RETURNS void LANGUAGE c AS 'x', 'v2';

        """;

    [TestMethod]
    [DataRow("HANDLER public.h2 VALIDATOR public.v", nameof(ForeignDataWrapperDefinition.Handler), DisplayName = "the handler")]
    [DataRow("HANDLER public.h VALIDATOR public.v2", nameof(ForeignDataWrapperDefinition.Validator), DisplayName = "the validator")]
    [DataRow("HANDLER public.h VALIDATOR public.v OPTIONS (debug 'true')", "Options", DisplayName = "the options")]
    public void EachPartOfAWrapperIsAChangeOnItsOwn(string changed, string property)
    {
        var detail = SingleDetail(
            Functions + "CREATE FOREIGN DATA WRAPPER w HANDLER public.h VALIDATOR public.v;",
            Functions + "CREATE FOREIGN DATA WRAPPER w " + changed + ";");

        Assert.AreEqual(property, detail.PropertyName);
    }

    [TestMethod]
    public void AWrappersCommentIsAChange()
    {
        var detail = SingleDetail(
            "CREATE FOREIGN DATA WRAPPER w; COMMENT ON FOREIGN DATA WRAPPER w IS 'old';",
            "CREATE FOREIGN DATA WRAPPER w; COMMENT ON FOREIGN DATA WRAPPER w IS 'new';");

        Assert.AreEqual(nameof(ForeignDataWrapperDefinition.Comment), detail.PropertyName);
    }

    [TestMethod]
    public void AServersStatedVersionIsAChange()
    {
        var detail = SingleDetail(
            "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s VERSION '17' FOREIGN DATA WRAPPER w;",
            "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s VERSION '18' FOREIGN DATA WRAPPER w;");

        Assert.AreEqual(nameof(ForeignServerDefinition.Version), detail.PropertyName);
        Assert.AreEqual("17", detail.OldValue?.ToString());
        Assert.AreEqual("18", detail.NewValue?.ToString());
    }

    [TestMethod]
    public void AServersCommentIsAChange()
    {
        var detail = SingleDetail(
            "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w; COMMENT ON SERVER s IS 'old';",
            "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w; COMMENT ON SERVER s IS 'new';");

        Assert.AreEqual(nameof(ForeignServerDefinition.Comment), detail.PropertyName);
    }

    [TestMethod]
    public void ChangedOptionsAreShownTogetherCommaSeparated()
    {
        var detail = SingleDetail(
            "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w OPTIONS (host 'db', port '5432');",
            "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w OPTIONS (host 'db2', port '5433');");

        Assert.AreEqual("Options", detail.PropertyName);
        Assert.AreEqual("host=db, port=5432", detail.OldValue?.ToString());
        Assert.AreEqual("host=db2, port=5433", detail.NewValue?.ToString());
    }

    [TestMethod]
    public void ForCurrentUserWithoutAConnectedRoleIsComparedAsWritten()
    {
        const string sql = "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w; CREATE USER MAPPING FOR CURRENT_USER SERVER s;";

        var changes = new DiffEngine().Diff(Build(sql), Build(sql));

        Assert.AreEqual(0, changes.Added.Count + changes.Removed.Count + changes.Modified.Count);
    }

    [TestMethod]
    public void ForCurrentUserMovesOnlyThatMappingToTheConnectedRole()
    {
        const string head = "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER s FOREIGN DATA WRAPPER w; CREATE USER MAPPING FOR bob SERVER s OPTIONS (user 'b'); ";
        var live = Build(head + "CREATE USER MAPPING FOR app SERVER s OPTIONS (user 'a');");
        live.ConnectedRole = "app";

        var changes = new DiffEngine().Diff(live, Build(head + "CREATE USER MAPPING FOR CURRENT_USER SERVER s OPTIONS (user 'a');"));

        Assert.AreEqual(0, changes.Added.Count + changes.Removed.Count + changes.Modified.Count);
    }

    private static ModificationDetail SingleDetail(string live, string project)
    {
        var changes = new DiffEngine().Diff(Build(live), Build(project));
        Assert.IsEmpty(changes.Added);
        Assert.IsEmpty(changes.Removed);
        return changes.Modified.Single().Details.Single();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

// G-459 (package P6)
using Hkmast.Diff;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// The <c>GRANT</c> text for the objects and forms the other grant tests leave out: a foreign data wrapper and a server, column privileges, an object key
/// hkmast does not know, a grant built from its key alone (no object name), and a routine's argument types, each quoted only when it has to be.
/// </summary>
[TestClass]
public sealed class GrantSqlBuilderDeployTests
{
    [TestMethod]
    public void AForeignDataWrapperAndAServerAreGrantedByName()
    {
        Assert.AreEqual("GRANT USAGE ON FOREIGN DATA WRAPPER \"w\" TO \"u\";", Sql(Grant("foreign data wrapper:w", ["USAGE"])));
        Assert.AreEqual("GRANT USAGE ON FOREIGN SERVER \"s\" TO \"u\";", Sql(Grant("server:s", ["USAGE"])));
    }

    [TestMethod]
    public void AKeyWhoseKindOnlyStartsLikeAKnownOneIsNotWrittenAsThatKind()
    {
        Assert.AreEqual("-- TODO: Unrecognized grant object key 'tablespace:ts' for 'public.tablespace:ts->u'.", Sql(Grant("tablespace:ts", ["CREATE"])));
    }

    [TestMethod]
    public void AllPrivilegesOnColumnsNameTheColumns()
    {
        var grant = Grant("table:public.t", []) with { ObjectName = "t", Columns = ["a", "b"] };

        Assert.AreEqual("GRANT ALL PRIVILEGES (\"a\", \"b\") ON TABLE \"public\".\"t\" TO \"u\";", Sql(grant));
    }

    [TestMethod]
    public void EachPrivilegeOnColumnsNamesTheColumns()
    {
        var grant = Grant("table:public.t", ["SELECT", "UPDATE"]) with { ObjectName = "t", Columns = ["a"] };

        Assert.AreEqual("GRANT SELECT (\"a\"), UPDATE (\"a\") ON TABLE \"public\".\"t\" TO \"u\";", Sql(grant));
    }

    [TestMethod]
    [DataRow("table:s.t", "TABLE \"s\".\"t\"")]
    [DataRow("table:t", "TABLE \"t\"")]
    [DataRow("table:s.\"a.b\"", "TABLE \"s\".\"a.b\"")]
    [DataRow("function:s.f(int4)", "FUNCTION \"s\".\"f\"(int4)")]
    [DataRow("function:f(pg_catalog.int4)", "FUNCTION \"f\"(pg_catalog.int4)")]
    [DataRow("function:s.f", "FUNCTION \"s\".\"f\"()")]
    [DataRow("function:s.f(int4, text)", "FUNCTION \"s\".\"f\"(int4, text)")]
    public void AGrantWithoutItsObjectNameIsReadFromItsKey(string objectKey, string target)
    {
        // The grant's own schema is the key's: a key without one has none, though the grant's is public.
        Assert.AreEqual($"GRANT EXECUTE ON {target} TO \"u\";", Sql(Grant(objectKey, ["EXECUTE"])));
    }

    [TestMethod]
    public void ARoutinesArgumentTypesAreQuotedOnlyWhereTheyHaveToBe()
    {
        var grant = Grant("function:public.f(int4,public.MyType[])", ["EXECUTE"]) with { ObjectName = "f", ObjectArgumentTypes = ["int4", "public.MyType[]", "my_type$1"] };

        Assert.AreEqual("GRANT EXECUTE ON FUNCTION \"public\".\"f\"(int4, public.\"MyType\"[], my_type$1) TO \"u\";", Sql(grant));
    }

    private static string Sql(GrantDefinition grant)
        => new CreateOperation { NodeId = grant.Key, NodeKind = ChangeNodeKind.Grant, Node = grant }.GenerateSql();

    private static GrantDefinition Grant(string objectKey, IReadOnlyList<string> privileges)
        => new($"public.{objectKey}->u", $"{objectKey}->u", "public", objectKey, "u", privileges, [], [], [], [], [], [], [], []);
}

using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core.Tests;

/// <summary>
/// G-387: the parts of <see cref="ServerRoutineParameterDefaultRenderer"/> that need no server: the temporary function's argument list, the guard that keeps
/// anything but those arguments out of it, reading the server's answer, and putting it on the parameters. The server round trip is covered by
/// <c>PgProj.Integration.Tests/RoutineParameterDefaultEndToEndTests</c>.
/// </summary>
[TestClass]
public sealed class ServerRoutineParameterDefaultRendererTests
{
    [TestMethod]
    public void TheArgumentsAreWrittenWithoutOutputsAndWithEachDefaultAsWritten()
    {
        var signature = Signature("CREATE FUNCTION app.f(\"A\" INT, INOUT b text DEFAULT lower('X'), VARIADIC c int[] DEFAULT ARRAY[1], OUT r int) LANGUAGE sql AS 'SELECT 1, 2';");
        var sql = ServerRoutineParameterDefaultRenderer.ArgumentsSql(signature);

        Assert.AreEqual("\"A\" INT, \"b\" text DEFAULT lower('X'), VARIADIC \"c\" int[] DEFAULT ARRAY[1]", sql);
        Assert.IsTrue(new ServerRoutineParameterDefaultRenderer(new PgQueryParser()).IsArgumentList(sql, 3));
    }

    [TestMethod]
    [DataRow("a int DEFAULT 1) RETURNS void LANGUAGE sql AS 'SELECT 1'; DROP TABLE app.t; CREATE FUNCTION pg_temp.g(b int", 1)]
    [DataRow("a int DEFAULT 1) RETURNS void LANGUAGE sql SECURITY DEFINER AS 'SELECT 1'; --", 1)]
    [DataRow("a int DEFAULT 1, b int", 1)]
    [DataRow("a int DEFAULT (1", 1)]
    public void AnythingButTheArgumentsIsRejected(string arguments, int count)
        => Assert.IsFalse(new ServerRoutineParameterDefaultRenderer(new PgQueryParser()).IsArgumentList(arguments, count));

    [TestMethod]
    public void TheServersAnswerIsOneDefaultPerArgumentAndGoesOnTheArgumentsInOrder()
    {
        var defaults = ServerRoutineParameterDefaultRenderer.ReadDefaults("""[null, "lower('X'::text)", "ARRAY[1]"]""");
        Assert.IsNotNull(defaults);
        CollectionAssert.AreEqual(new[] { null, "lower('X'::text)", "ARRAY[1]" }, defaults.ToArray());
        Assert.IsNull(ServerRoutineParameterDefaultRenderer.ReadDefaults(null));

        var signature = ServerRoutineParameterDefaultRenderer.WithRenderings(
            Signature("CREATE FUNCTION app.f(a int, OUT r int, b text DEFAULT lower('X'), c int[] DEFAULT ARRAY[1]) LANGUAGE sql AS 'SELECT 1';"),
            defaults);

        Assert.IsTrue(signature.HasServerRenderedDefaults);
        CollectionAssert.AreEqual(
            new[] { null, null, "lower('X'::text)", "ARRAY[1]" },
            signature.Parameters.Select(static parameter => parameter.ServerRenderedDefault).ToArray());
    }

    private static RoutineSignature Signature(string sql)
        => new SemanticBuilder().Build([new PgQueryParser().Parse("CREATE SCHEMA app; " + sql)]).Functions.Values.Single().Signature!;
}

// G-459 (package P1)
using PgProj.Diff;
using PgProj.Semantics;
using static PgProj.Deploy.Tests.CreateSqlSupport;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-459: a column whose type the model knows only by its normalized name (one made in code, or read without the text the project wrote) is written from that name:
/// the SQL-standard spelling of a built-in keyword type, its modifiers, an <c>interval</c>'s fields and precision where the grammar puts them, and its array brackets.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ColumnTypeFallbackDeployTests
{
    [TestMethod]
    [DataRow("smallint", "smallint")]
    [DataRow("int", "integer")]
    [DataRow("bigint", "bigint")]
    [DataRow("real", "real")]
    [DataRow("double precision", "double precision")]
    [DataRow("boolean", "boolean")]
    [DataRow("char(3)", "character(3)")]
    [DataRow("varchar(20)", "character varying(20)")]
    [DataRow("bit varying(3)", "bit varying(3)")]
    [DataRow("numeric(10,2)", "numeric(10,2)")]
    [DataRow("timestamptz(3)", "timestamptz(3)")]
    [DataRow("interval day to second(3)", "interval day to second(3)")]
    [DataRow("interval(2)", "interval(2)")]
    [DataRow("interval hour", "interval hour")]
    [DataRow("interval", "interval")]
    [DataRow("int[][]", "integer[][]")]
    [DataRow("numeric(5)[]", "numeric(5)[]")]
    public void AColumnKnownOnlyByItsNormalizedTypeIsWrittenWithTheSqlStandardSpelling(string written, string expected)
    {
        Assert.AreEqual($"    \"c\" {expected}", ColumnLine(written, static column => column with { WrittenType = null }));
    }

    [TestMethod]
    public void AColumnWithNoTypeAtAllIsWrittenAsText()
    {
        Assert.AreEqual("    \"c\" text", ColumnLine("int", static column => column with { WrittenType = null, DataType = null }));
    }

    private static string ColumnLine(string type, Func<ColumnDefinition, ColumnDefinition> change)
    {
        var table = Build($"CREATE TABLE public.t (c {type});").Tables["public.t"];
        var sql = Generate(table with { Columns = table.Columns.Select(change).ToList() }, ChangeNodeKind.Table);
        return sql.Split('\n')[1];
    }
}

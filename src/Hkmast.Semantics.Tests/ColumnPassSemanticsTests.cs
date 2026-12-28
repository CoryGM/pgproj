// G-460 (package P5)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What the column pass makes of a table's columns: the NOT NULL a primary key implies (G-39) only on the table it names, a serial's sequence and its options
/// (G-57), a column comment only on the table it names, and where a column with no place of its own is reported (G-309e).
/// </summary>
[TestClass]
public sealed class ColumnPassSemanticsTests
{
    [TestMethod]
    public void APrimaryKeyOnATableTheProjectLacksDoesNotMakeASameNamedTableInAnotherSchemaNotNull()
    {
        var model = Build("""
            CREATE SCHEMA s;
            CREATE TABLE s.t (a integer);
            ALTER TABLE public.t ADD PRIMARY KEY (a);
            """);

        Assert.IsNull(model.Tables["s.t"].Columns.Single().IsNullable);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Message.Contains("public.t", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void APrimaryKeyMakesItsColumnsNotNullAndLeavesTheOthers()
    {
        var model = Build("CREATE TABLE public.t (a integer NULL, b integer, c integer, PRIMARY KEY (a, b));");
        var columns = model.Tables["public.t"].Columns;

        Assert.IsFalse(columns[0].IsNullable);
        Assert.IsFalse(columns[1].IsNullable);
        Assert.IsNull(columns[2].IsNullable);
    }

    [TestMethod]
    [DataRow("smallserial", "32767", DisplayName = "smallserial")]
    [DataRow("serial", "2147483647", DisplayName = "serial")]
    [DataRow("bigserial", "9223372036854775807", DisplayName = "bigserial")]
    public void ASerialsSequenceHasPostgresDefaultsForItsType(string type, string maxValue)
    {
        var model = Build($"CREATE TABLE public.t (a {type});");
        var sequence = model.Sequences["public.t_a_seq"];

        Assert.AreEqual("1", sequence.IncrementBy);
        Assert.AreEqual("1", sequence.MinValue);
        Assert.AreEqual(maxValue, sequence.MaxValue);
        Assert.AreEqual("1", sequence.StartValue);
        Assert.AreEqual("1", sequence.CacheSize);
        Assert.IsFalse(sequence.IsIdentityOwned);
        Assert.AreEqual("public.t", sequence.OwnedByTable);
        Assert.AreEqual("a", sequence.OwnedByColumn);
    }

    [TestMethod]
    public void AColumnCommentOnATableTheProjectLacksIsNotPutOnASameNamedTableInAnotherSchema()
    {
        var model = Build("""
            CREATE SCHEMA s;
            CREATE TABLE s.t (a integer);
            COMMENT ON COLUMN public.t.a IS 'not for s.t';
            """);

        Assert.IsNull(model.Tables["s.t"].Columns.Single().Comment);
    }

    [TestMethod]
    public void ATypedTablesColumnWithNoOptionsIsPlacedAtItsTable()
    {
        var tree = new PgQueryParser().Parse("""
            CREATE TYPE public.pair AS (x integer, y integer);
            CREATE TABLE public.t OF public.pair (y WITH OPTIONS NOT NULL);
            """) with { FilePath = "t.sql" };
        var model = new SemanticPipeline().Execute([tree]);
        var table = model.Tables["public.t"];
        var x = table.Columns.Single(static column => column.Name == "x");

        Assert.IsNotNull(table.Location);
        Assert.AreEqual(table.Location, x.Location);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

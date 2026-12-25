// G-460 (package P5)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-136: a typed table of a type that is not composite is reported, what it says of a field its type lacks is reported where it is written, and its columns take
/// their fields' collations (G-192).
/// </summary>
[TestClass]
public sealed class TypedTableExpansionTests
{
    [TestMethod]
    public void ATypedTableOfAnEnumIsReportedAndKeepsNoColumns()
    {
        var model = Build("""
            CREATE TYPE public.e AS ENUM ('a');
            CREATE TABLE public.t OF public.e;
            """);

        var error = model.Diagnostics.Single(static diagnostic => diagnostic.Source == "TypedTableExpansion");
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, error.Severity);
        StringAssert.Contains(error.Message, "is of type 'public.e', which is not a composite type this project declares");
        Assert.AreEqual(0, model.Tables["public.t"].Columns.Count);
        Assert.IsFalse(model.Types["public.e"].HasTypedTables);
    }

    [TestMethod]
    public void OptionsForAFieldTheTypeLacksAreReportedWhereTheyAreWritten()
    {
        var tree = new PgQueryParser().Parse("""
            CREATE TYPE public.pair AS (x integer, y integer);
            CREATE TABLE public.t OF public.pair (
                z WITH OPTIONS NOT NULL);
            """) with { FilePath = "t.sql" };
        var model = new SemanticPipeline().Execute([tree]);

        var error = model.Diagnostics.Single(static diagnostic => diagnostic.Source == "TypedTableExpansion");
        Assert.AreEqual("Typed table 'public.t' gives WITH OPTIONS for column 'z', which its type has no field for.", error.Message);
        Assert.AreEqual("t.sql", error.Location!.FilePath);
        Assert.AreEqual(3, error.Location.Line);
        Assert.AreEqual(5, error.Location.Column);
    }

    [TestMethod]
    public void ATypedTablesColumnsHaveTheirFieldsCollations()
    {
        var model = Build("""
            CREATE TYPE public.pair AS (x integer, y text COLLATE "C");
            CREATE TABLE public.t OF public.pair (x WITH OPTIONS NOT NULL);
            """);
        var columns = model.Tables["public.t"].Columns;

        Assert.IsNull(columns[0].CollationName);
        Assert.AreEqual("C", columns[1].CollationName);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

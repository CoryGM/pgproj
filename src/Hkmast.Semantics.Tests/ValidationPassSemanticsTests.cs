// G-460 (package P5)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What the structural validation reports: a constraint or an index on a table the project lacks (not one of that name in another schema), a column with no type, a
/// table with a column twice, and where the rename of a kept column is warned about (G-458).
/// </summary>
[TestClass]
public sealed class ValidationPassSemanticsTests
{
    [TestMethod]
    public void AConstraintOnATableTheProjectLacksIsReportedEvenWithASameNamedTableInAnotherSchema()
    {
        var model = Build("""
            CREATE SCHEMA s;
            CREATE TABLE s.missing (a integer);
            ALTER TABLE public.missing ADD CONSTRAINT c CHECK (a > 1);
            """);

        var diagnostic = model.Diagnostics.Single(static diagnostic => diagnostic.Source == "ValidationPass");
        Assert.AreEqual("Constraint 'public.missing.c' references missing owning table 'public.missing'.", diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, diagnostic.Severity);
    }

    [TestMethod]
    public void AnIndexOnATableTheProjectLacksIsReportedEvenWithASameNamedTableInAnotherSchema()
    {
        var model = Build("""
            CREATE SCHEMA s;
            CREATE TABLE s.missing (a integer);
            CREATE INDEX i ON public.missing (a);
            """);

        Assert.AreEqual(
            "Index 'public.i' references missing owning table 'public.missing'.",
            model.Diagnostics.Single(static diagnostic => diagnostic.Source == "ValidationPass").Message);
    }

    [TestMethod]
    public void AColumnWithNoTypeIsAnError()
    {
        // A typed table whose type the project does not declare keeps only the columns it gives options for, which have no type.
        var model = Build("CREATE TABLE public.t OF public.nope (x WITH OPTIONS NOT NULL);");

        var error = model.Diagnostics.Single(static diagnostic => diagnostic.Source == "ValidationPass");
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, error.Severity);
        Assert.AreEqual("Column 'public.t.x' is missing a raw type.", error.Message);
    }

    [TestMethod]
    public void ATableWithAColumnTwiceIsAnErrorAtTheTable()
    {
        // The parser and the passes before this one keep a duplicate as written; a later pass cannot take one, so the pass is given such a model directly.
        var tree = new PgQueryParser().Parse("CREATE TABLE public.t (a integer, b integer);") with { FilePath = "t.sql" };
        var model = new SemanticPipeline().Execute([tree]);
        var table = model.Tables["public.t"];
        var twice = model with
        {
            Tables = new Dictionary<string, TableDefinition>(model.Tables) { ["public.t"] = table with { Columns = [.. table.Columns, table.Columns[0], table.Columns[1], table.Columns[1]] } },
            Diagnostics = [],
        };

        var diagnostics = new ValidationPass().Execute(twice).Diagnostics;

        CollectionAssert.AreEqual(
            new[] { "Table 'public.t' contains duplicate column 'a'.", "Table 'public.t' contains duplicate column 'b'." },
            diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
        Assert.IsTrue(diagnostics.All(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error));
        Assert.AreEqual(table.Location, diagnostics[0].Location);
        Assert.IsNotNull(table.Location);
    }

    [TestMethod]
    public void TheRenameOfAKeptColumnIsWarnedAtTheTableWhenTheColumnHasNoWrittenType()
    {
        // A serial column's type is not placed (it is not a type of its own).
        var tree = new PgQueryParser().Parse("CREATE TABLE public.t (a integer,\n    -- @renamed-from: a\n    b serial);") with { FilePath = "t.sql" };
        var model = new SemanticPipeline().Execute([tree]);

        var warning = model.Diagnostics.Single(static diagnostic => diagnostic.Source == "ValidationPass");
        StringAssert.StartsWith(warning.Message, "The column public.t.b is marked -- @renamed-from: a");
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, warning.Severity);
        Assert.IsNotNull(warning.Location);
        Assert.AreEqual(model.Tables["public.t"].Location, warning.Location);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

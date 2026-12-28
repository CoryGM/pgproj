using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: the diff records a diagnostic for a malformed model (an object without a key or a name, a table listing a blank or unknown constraint), and none for a
/// well-formed one.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DiffDiagnosticsTests
{
    private const string Sql = "CREATE TABLE public.t (a int, CONSTRAINT t_a_check CHECK (a > 0)); CREATE SEQUENCE public.s;";

    [TestMethod]
    public void AWellFormedDiffRecordsNoDiagnostics()
    {
        Assert.IsEmpty(new DiffEngine().Execute(Build(Sql), Build(Sql.Replace("a > 0", "a > 1", StringComparison.Ordinal))).Diagnostics);
    }

    [TestMethod]
    public void AnObjectWithoutAKeyIsReported()
    {
        var model = Build(Sql);
        model.Sequences = model.Sequences.ToDictionary(static pair => pair.Key, static pair => pair.Value with { Key = " " }, SqlIdentifiers.NameComparer);

        var messages = new DiffEngine().Execute(Build(Sql), model).Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();

        CollectionAssert.Contains(messages, "Malformed semantic object 'Sequence' is missing a key.");
    }

    [TestMethod]
    public void AnObjectWithoutANameIsReported()
    {
        var model = Build(Sql);
        model.Sequences = model.Sequences.ToDictionary(static pair => pair.Key, static pair => pair.Value with { Name = "" }, SqlIdentifiers.NameComparer);

        var messages = new DiffEngine().Execute(model, Build(Sql)).Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();

        CollectionAssert.Contains(messages, "Malformed semantic object 'Sequence' with key 'public.s' is missing a name.");
    }

    [TestMethod]
    public void ABlankOrUnknownConstraintKeyOnATableIsReportedAndSkipped()
    {
        var model = Build(Sql);
        model.Tables = model.Tables.ToDictionary(
            static pair => pair.Key,
            static pair => pair.Value with { ConstraintKeys = [.. pair.Value.ConstraintKeys, " ", "public.t.missing"] },
            SqlIdentifiers.NameComparer);

        var result = new DiffEngine().Execute(model, Build(Sql.Replace("a > 0", "a > 1", StringComparison.Ordinal)));
        var messages = result.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();

        CollectionAssert.Contains(messages, "Table 'public.t' contains a blank constraint key.");
        CollectionAssert.Contains(messages, "Constraint 'public.t.missing' referenced by table 'public.t' was not found during diffing.");
        Assert.IsFalse(messages.Any(static message => message.StartsWith("Constraint ' '", StringComparison.Ordinal)), "a blank key is not looked up");
    }

    [TestMethod]
    public void ColumnsWithoutKeysAreMatchedByName()
    {
        const string Table = "CREATE TABLE public.t (a int, b int);";
        static DatabaseModel Keyless(DatabaseModel model)
        {
            model.Tables = model.Tables.ToDictionary(
                static pair => pair.Key,
                static pair => pair.Value with { Columns = pair.Value.Columns.Select(static column => column with { Key = " " }).ToArray() },
                SqlIdentifiers.NameComparer);
            return model;
        }

        var result = new DiffEngine().Execute(Keyless(Build(Table)), Keyless(Build(Table)));

        Assert.IsEmpty(result.ModifiedColumns);
        Assert.IsEmpty(result.AddedColumns);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

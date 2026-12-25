// G-460 (package P4)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: what <c>SemanticCyclePass</c> and <c>SemanticGraphPass</c> report for a dependency cycle: the cycle from its first object back to it, once, placed at
/// that object; an edge through each of the lists an object names its dependencies in; and the semantic graph's edges and order.
/// </summary>
[TestClass]
public sealed class SemanticCycleDetectionTests
{
    private const string File = "/project/sql/cycle.sql";
    private const string CyclePass = "Semantic dependency cycle detected: ";
    private const string GraphPass = "Dependency cycle detected in semantic graph: ";

    private const string FunctionCycle = """
        CREATE FUNCTION public.a(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN public.b(n - 1) ELSE 0 END $$;
        CREATE FUNCTION public.b(n int) RETURNS int LANGUAGE sql AS $$ SELECT CASE WHEN n > 0 THEN public.a(n - 1) ELSE 1 END $$;
        """;

    // A column of the view's row type, and the view reads the table: neither can be created first.
    private const string TableViewCycle = """
        CREATE TABLE public.t (id int, x public.v);
        CREATE VIEW public.v AS SELECT id FROM public.t;
        """;

    // A composite type with a field of the table's row type, and a column of the composite type.
    private const string TableTypeCycle = """
        CREATE TYPE public.ct AS (a public.t3);
        CREATE TABLE public.t3 (id int, x public.ct);
        """;

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }]);

    private static SemanticDiagnostic[] Reports(DatabaseModel model, string prefix)
        => model.Diagnostics.Where(diagnostic => diagnostic.Message.StartsWith(prefix, StringComparison.Ordinal)).ToArray();

    private static string[] Messages(DatabaseModel model, string prefix) => Reports(model, prefix).Select(static diagnostic => diagnostic.Message).ToArray();

    [TestMethod]
    [DataRow(CyclePass, nameof(SemanticCyclePass))]
    [DataRow(GraphPass, nameof(SemanticGraphPass))]
    public void ACycleIsReportedFromItsFirstObjectBackToItAtThatObject(string prefix, string source)
    {
        var model = Build(FunctionCycle);

        var report = Reports(model, prefix).Single();
        Assert.AreEqual($"{prefix}public.a(int4) -> public.b(int4) -> public.a(int4).", report.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, report.Severity);
        Assert.AreEqual(source, report.Source);
        Assert.AreEqual(File, report.Location?.FilePath);
        Assert.AreEqual(1, report.Location?.Line);
    }

    [TestMethod]
    [DataRow(CyclePass)]
    [DataRow(GraphPass)]
    public void ACycleThroughACompositeTypesFieldIsReported(string prefix)
    {
        var model = Build(TableTypeCycle);

        CollectionAssert.AreEqual(new[] { $"{prefix}public.t3 -> public.ct -> public.t3." }, Messages(model, prefix));
        Assert.AreEqual(2, Reports(model, prefix)[0].Location?.Line);
    }

    [TestMethod]
    [DataRow(CyclePass)]
    [DataRow(GraphPass)]
    public void ACycleReachedThroughAnObjectOutsideItIsReportedFromWhereItStarts(string prefix)
    {
        // public.a0 is looked at first and leads into the cycle, but is not part of it.
        var model = Build("""
            CREATE TABLE public.a0 (id int, x public.v);
            CREATE TABLE public.t (id int, x public.v);
            CREATE VIEW public.v AS SELECT id FROM public.t;
            """);

        CollectionAssert.AreEqual(new[] { $"{prefix}public.v -> public.t -> public.v." }, Messages(model, prefix));
        Assert.AreEqual(3, Reports(model, prefix)[0].Location?.Line);
    }

    [TestMethod]
    [DataRow(CyclePass)]
    [DataRow(GraphPass)]
    public void ADependencyLookedAtBeforeTheCycleIsNotPartOfIt(string prefix)
    {
        // The table's composite column is followed first and leads nowhere; the cycle is the table and the view alone.
        var model = Build("""
            CREATE TYPE public.ct2 AS (n int);
            CREATE TABLE public.t5 (id int, a public.ct2, w public.v3);
            CREATE VIEW public.v3 AS SELECT id FROM public.t5;
            """);

        CollectionAssert.AreEqual(new[] { $"{prefix}public.t5 -> public.v3 -> public.t5." }, Messages(model, prefix));
    }

    [TestMethod]
    public void EachPassRefusesNoModel()
    {
        Assert.ThrowsExactly<ArgumentNullException>(static () => new SemanticCyclePass().Execute(null!));
        Assert.ThrowsExactly<ArgumentNullException>(static () => new SemanticGraphPass().Execute(null!));
        Assert.ThrowsExactly<ArgumentNullException>(static () => new SemanticCycleExplanationPass().Execute(null!));
    }

    // Each list an object names its dependencies in is an edge on its own. A model built from SQL fills both the resolved and the written list, so each case
    // keeps only one of them on one object of the cycle and runs the passes again.

    [TestMethod]
    public void AResolvedTableAloneIsAnEdge()
        => AssertCycleThroughView(static view => view with { ReferencedTables = [] }, graphToo: true);

    [TestMethod]
    public void AWrittenTableAloneIsAnEdge()
        => AssertCycleThroughView(static view => view with { ResolvedTables = [] }, graphToo: true);

    [TestMethod]
    public void AResolvedColumnAloneIsAnEdgeToItsTable()
        => AssertCycleThroughView(static view => view with { ResolvedTables = [], ReferencedTables = [], ResolvedColumns = [Column("public.t.id")] }, graphToo: false);

    [TestMethod]
    public void AWrittenColumnAloneIsAnEdgeToItsTable()
        => AssertCycleThroughView(static view => view with { ResolvedTables = [], ReferencedTables = [], ReferencedColumns = ["public.t.id"] }, graphToo: false);

    [TestMethod]
    public void AResolvedTypeAloneIsAnEdge()
        => AssertCycleThroughTable(static table => table with { ReferencedTypes = [] });

    [TestMethod]
    public void AWrittenTypeAloneIsAnEdge()
        => AssertCycleThroughTable(static table => table with { ResolvedTypes = [] });

    [TestMethod]
    public void AWrittenFunctionAloneIsAnEdge()
    {
        var model = Build(FunctionCycle);
        var a = model.Functions["public.a(int4)"];
        model.Functions = new Dictionary<string, FunctionDefinition>(model.Functions, SqlIdentifiers.NameComparer)
        {
            [a.Key] = a with { ResolvedFunctions = [], ReferencedFunctions = ["public.b(int4)"] },
        };

        RunAgain(model);

        CollectionAssert.AreEqual(new[] { $"{CyclePass}public.a(int4) -> public.b(int4) -> public.a(int4)." }, Messages(model, CyclePass));
        CollectionAssert.AreEqual(new[] { $"{GraphPass}public.a(int4) -> public.b(int4) -> public.a(int4)." }, Messages(model, GraphPass));
    }

    [TestMethod]
    public void TheGraphOrdersAnObjectAfterWhatItReads()
    {
        var model = Build("""
            CREATE TABLE public.t (id int);
            CREATE VIEW public.v AS SELECT id FROM public.t;
            """);

        CollectionAssert.AreEqual(new[] { "public.t" }, model.SemanticGraph.Edges["public.v"].ToArray());
        Assert.IsLessThan(model.SemanticGraph.TopologicalOrder.IndexOf("public.v"), model.SemanticGraph.TopologicalOrder.IndexOf("public.t"));
    }

    private static ColumnDefinition Column(string key) => Build("CREATE TABLE public.t (id int);").Tables["public.t"].Columns.Single(column => column.Key == key);

    private static void AssertCycleThroughView(Func<ViewDefinition, ViewDefinition> keepOnly, bool graphToo)
    {
        var model = Build(TableViewCycle);
        var view = model.Views["public.v"];
        model.Views = new Dictionary<string, ViewDefinition>(model.Views, SqlIdentifiers.NameComparer) { [view.Key] = keepOnly(view) };

        RunAgain(model);

        CollectionAssert.AreEqual(new[] { $"{CyclePass}public.t -> public.v -> public.t." }, Messages(model, CyclePass));
        if (graphToo)
        {
            CollectionAssert.AreEqual(new[] { $"{GraphPass}public.t -> public.v -> public.t." }, Messages(model, GraphPass));
        }
    }

    private static void AssertCycleThroughTable(Func<TableDefinition, TableDefinition> keepOnly)
    {
        var model = Build(TableTypeCycle);
        var table = model.Tables["public.t3"];
        model.Tables = new Dictionary<string, TableDefinition>(model.Tables, SqlIdentifiers.NameComparer) { [table.Key] = keepOnly(table) };

        RunAgain(model);

        CollectionAssert.AreEqual(new[] { $"{CyclePass}public.t3 -> public.ct -> public.t3." }, Messages(model, CyclePass));
        CollectionAssert.AreEqual(new[] { $"{GraphPass}public.t3 -> public.ct -> public.t3." }, Messages(model, GraphPass));
    }

    private static void RunAgain(DatabaseModel model)
    {
        model.Diagnostics = new List<SemanticDiagnostic>();
        model.SemanticGraph = new SemanticGraph();
        new SemanticCyclePass().Execute(model);
        new SemanticGraphPass().Execute(model);
    }
}

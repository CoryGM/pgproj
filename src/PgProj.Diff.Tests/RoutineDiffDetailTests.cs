using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: each detail a function's or procedure's modification records, checked on its own: its language, result, the lists read from its body, its body's tree,
/// a body PostgreSQL rendered on one side only, and when the server's renderings of parameter defaults are compared and aligned (G-387). Found by mutation testing
/// of <see cref="DiffEngine"/>'s routine details.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RoutineDiffDetailTests
{
    private const string FunctionSql = "CREATE SCHEMA app; CREATE FUNCTION app.f(v integer) RETURNS integer LANGUAGE sql AS 'SELECT 1';";
    private const string ProcedureSql = "CREATE SCHEMA app; CREATE PROCEDURE app.p(v integer) LANGUAGE sql AS 'SELECT 1';";

    [TestMethod]
    public void AFunctionInAnotherLanguageRecordsIt()
    {
        var detail = FunctionChange(Build(FunctionSql), WithFunction(Build(FunctionSql), static function => function with { Language = "plpgsql" }))
            .Details.Single(static detail => detail.PropertyName == nameof(FunctionDefinition.Language));

        Assert.AreEqual("sql", detail.OldValue);
        Assert.AreEqual("plpgsql", detail.NewValue);
    }

    [TestMethod]
    public void AProcedureInAnotherLanguageRecordsIt()
    {
        var detail = ProcedureChange(Build(ProcedureSql), WithProcedure(Build(ProcedureSql), static procedure => procedure with { Language = "plpgsql" }))
            .Details.Single(static detail => detail.PropertyName == nameof(ProcedureDefinition.Language));

        Assert.AreEqual("sql", detail.OldValue);
        Assert.AreEqual("plpgsql", detail.NewValue);
    }

    [TestMethod]
    public void AFunctionWithAnotherResultRecordsIt()
    {
        var oldModel = Build("CREATE SCHEMA app; CREATE FUNCTION app.f(v integer) RETURNS integer LANGUAGE sql AS 'SELECT 1';");
        var newModel = Build("CREATE SCHEMA app; CREATE FUNCTION app.f(v integer) RETURNS bigint LANGUAGE sql AS 'SELECT 1';");

        var detail = FunctionChange(oldModel, newModel).Details.Single(static detail => detail.PropertyName == "Signature.Result");

        StringAssert.Contains(detail.OldValue, "int4");
        StringAssert.Contains(detail.NewValue, "int8");
    }

    [TestMethod]
    [DataRow(nameof(FunctionDefinition.ReferencedTables))]
    [DataRow(nameof(FunctionDefinition.ReferencedColumns))]
    [DataRow(nameof(FunctionDefinition.ReferencedTypes))]
    [DataRow(nameof(FunctionDefinition.ReferencedFunctions))]
    public void AFunctionsChangedReferenceListIsRecorded(string propertyName)
    {
        var oldModel = WithFunction(Build(FunctionSql), function => WithList(function, propertyName, "s.one"));
        var newModel = WithFunction(Build(FunctionSql), function => WithList(function, propertyName, "s.two"));

        var detail = FunctionChange(oldModel, newModel).Details.Single(detail => detail.PropertyName == propertyName);

        Assert.AreEqual("s.one", detail.OldValue);
        Assert.AreEqual("s.two", detail.NewValue);
    }

    [TestMethod]
    [DataRow(nameof(ProcedureDefinition.ReferencedTables))]
    [DataRow(nameof(ProcedureDefinition.ReferencedColumns))]
    [DataRow(nameof(ProcedureDefinition.ReferencedTypes))]
    [DataRow(nameof(ProcedureDefinition.ReferencedFunctions))]
    public void AProceduresChangedReferenceListIsRecorded(string propertyName)
    {
        var oldModel = WithProcedure(Build(ProcedureSql), procedure => WithList(procedure, propertyName, "s.one"));
        var newModel = WithProcedure(Build(ProcedureSql), procedure => WithList(procedure, propertyName, "s.two"));

        var detail = ProcedureChange(oldModel, newModel).Details.Single(detail => detail.PropertyName == propertyName);

        Assert.AreEqual("s.one", detail.OldValue);
        Assert.AreEqual("s.two", detail.NewValue);
    }

    [TestMethod]
    public void AFunctionWhoseBodyTreeDiffersIsAChangeEvenWithTheSameNormalizedExpressions()
    {
        var oldModel = WithFunction(Build(FunctionSql), static function => function with { BodyExpressionNode = Tree("a"), NormalizedExpressions = ["same"] });
        var newModel = WithFunction(Build(FunctionSql), static function => function with { BodyExpressionNode = Tree("b"), NormalizedExpressions = ["same"] });

        Assert.IsTrue(FunctionChange(oldModel, newModel).Details.Any(static detail => detail.PropertyName == nameof(FunctionDefinition.BodyExpressionNode)));
    }

    [TestMethod]
    public void AProcedureWhoseBodyTreeDiffersIsAChangeEvenWithTheSameNormalizedExpressions()
    {
        var oldModel = WithProcedure(Build(ProcedureSql), static procedure => procedure with { BodyExpressionNode = Tree("a"), NormalizedExpressions = ["same"] });
        var newModel = WithProcedure(Build(ProcedureSql), static procedure => procedure with { BodyExpressionNode = Tree("b"), NormalizedExpressions = ["same"] });

        Assert.IsTrue(ProcedureChange(oldModel, newModel).Details.Any(static detail => detail.PropertyName == nameof(ProcedureDefinition.BodyExpressionNode)));
    }

    [TestMethod]
    public void AProcedureBodyRenderedOnOneSideOnlyIsComparedByWhatBothSidesHave()
    {
        var oldModel = WithProcedure(Build(ProcedureSql), static procedure => procedure with { ServerRenderedBody = "BEGIN ATOMIC SELECT 1; END" });
        var newModel = Build(ProcedureSql);

        Assert.IsEmpty(new DiffEngine().Execute(oldModel, newModel).ModifiedProcedures);
    }

    [TestMethod]
    public void DefaultsRenderedOnOneSideOnlyAreComparedAsWritten()
    {
        var live = Rendered(Defaulted("'x'"), "'x'::text");
        var project = Defaulted("'x'");

        Assert.IsEmpty(new DiffEngine().Execute(live, project).ModifiedFunctions);
        Assert.IsEmpty(new DiffEngine().Execute(project, live).ModifiedFunctions);
    }

    [TestMethod]
    public void DefaultsRenderedOnBothSidesThatDifferOnlyInNestingAreNoChange()
    {
        var live = Rendered(Defaulted("true"), "((a > 0) AND ((a >= 1) AND (a <= 8)) AND (a < 9))");
        var project = Rendered(Defaulted("true"), "((a > 0) AND (a >= 1) AND (a <= 8) AND (a < 9))");

        Assert.IsEmpty(new DiffEngine().Execute(live, project).ModifiedFunctions);
    }

    [TestMethod]
    public void RenderedDefaultsAreNotAlignedAcrossAnotherNumberOfParameters()
    {
        // The project adds an OUT parameter: the renderings are not lined up one to one, and the parameters are a change.
        var live = Rendered(Build("CREATE SCHEMA app; CREATE FUNCTION app.f(v text DEFAULT 'x') RETURNS integer LANGUAGE sql AS 'SELECT 1';"), "'x'::text");
        var project = Rendered(Build("CREATE SCHEMA app; CREATE FUNCTION app.f(v text DEFAULT 'x', OUT r integer) LANGUAGE sql AS 'SELECT 1';"), "'x'::text");

        var change = FunctionChange(live, project);

        Assert.IsTrue(change.Details.Any(static detail => detail.PropertyName == "Signature.Parameters"));
    }

    private static FunctionDefinition WithList(FunctionDefinition function, string propertyName, string value)
        => propertyName switch
        {
            nameof(FunctionDefinition.ReferencedTables) => function with { ReferencedTables = [value] },
            nameof(FunctionDefinition.ReferencedColumns) => function with { ReferencedColumns = [value] },
            nameof(FunctionDefinition.ReferencedTypes) => function with { ReferencedTypes = [value] },
            _ => function with { ReferencedFunctions = [value] },
        };

    private static ProcedureDefinition WithList(ProcedureDefinition procedure, string propertyName, string value)
        => propertyName switch
        {
            nameof(ProcedureDefinition.ReferencedTables) => procedure with { ReferencedTables = [value] },
            nameof(ProcedureDefinition.ReferencedColumns) => procedure with { ReferencedColumns = [value] },
            nameof(ProcedureDefinition.ReferencedTypes) => procedure with { ReferencedTypes = [value] },
            _ => procedure with { ReferencedFunctions = [value] },
        };

    /// <summary>A body's tree, <c>column &gt; 0</c>, built afresh each time so two of them are compared node by node.</summary>
    private static ExpressionNode Tree(string column) => ExpressionNode.Operator(">", [ExpressionNode.Identifier(column), ExpressionNode.Literal("0")]);

    private static DatabaseModel Defaulted(string defaultExpression)
        => Build($"CREATE SCHEMA app; CREATE FUNCTION app.f(v text DEFAULT {defaultExpression}) RETURNS integer LANGUAGE sql AS 'SELECT 1';");

    /// <summary>The model with every parameter's default rendered as <paramref name="rendering"/> (an OUT parameter gets none).</summary>
    private static DatabaseModel Rendered(DatabaseModel model, string rendering)
        => WithFunction(model, function => function with
        {
            Signature = function.Signature! with
            {
                Parameters = [.. function.Signature.Parameters.Select(parameter => parameter.IsArgument ? parameter with { ServerRenderedDefault = rendering } : parameter)],
                HasServerRenderedDefaults = true,
            },
        });

    private static SemanticObjectModification<FunctionDefinition> FunctionChange(DatabaseModel oldModel, DatabaseModel newModel)
        => new DiffEngine().Execute(oldModel, newModel).ModifiedFunctions.Single();

    private static SemanticObjectModification<ProcedureDefinition> ProcedureChange(DatabaseModel oldModel, DatabaseModel newModel)
        => new DiffEngine().Execute(oldModel, newModel).ModifiedProcedures.Single();

    private static DatabaseModel WithFunction(DatabaseModel model, Func<FunctionDefinition, FunctionDefinition> change)
    {
        model.Functions = model.Functions.ToDictionary(static entry => entry.Key, entry => change(entry.Value), SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel WithProcedure(DatabaseModel model, Func<ProcedureDefinition, ProcedureDefinition> change)
    {
        model.Procedures = model.Procedures.ToDictionary(static entry => entry.Key, entry => change(entry.Value), SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

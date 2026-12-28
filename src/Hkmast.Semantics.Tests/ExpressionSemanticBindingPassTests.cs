// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="ExpressionSemanticBindingPass"/> binds in an expression tree and reports (G-460): a column a <c>CHECK</c> or an index predicate names
/// is its own table's column, found in the table's own schema when another schema has a table of the same name; a function a default calls is the
/// project's; a name written with its table, or its schema and table, is that column; and a name, a call, or a node it cannot read is reported, with
/// the severity it has. The diagnostics checked here are the pass's own: each test binds the model again with no diagnostics in it.
/// </summary>
[TestClass]
public sealed class ExpressionSemanticBindingPassTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE SCHEMA other;
        CREATE TABLE other.k (id int, b int);
        CREATE TABLE app.k (id int, b int);
        CREATE TABLE app.p (id int, x int);
        CREATE TYPE app.mood AS ENUM ('a');
        CREATE FUNCTION app.f() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;
        CREATE INDEX ki ON app.k (id) WHERE id > 0;
        ALTER TABLE app.k ADD CONSTRAINT kc CHECK (id > 0);
        CREATE TABLE app.d (id int DEFAULT app.f());
        CREATE VIEW app.v AS SELECT id FROM app.p;
        """;

    [TestMethod]
    public void AColumnOfACheckOrAnIndexPredicateIsItsOwnTables()
    {
        var model = Build(Schema);

        Assert.AreEqual("app.k.id", model.Constraints["app.k.kc"].CheckExpressionNode?.Children[0].Text);
        Assert.AreEqual("app.k.id", model.Indexes["app.ki"].PredicateExpressionNode?.Children[0].Text);
    }

    [TestMethod]
    public void AFunctionADefaultCallsIsTheProjects()
    {
        var model = Build(Schema);
        var function = model.Functions.Values.Single(static candidate => candidate.Name == "f");

        var call = model.Tables["app.d"].Columns.Single().DefaultExpressionNode;

        Assert.AreEqual("FunctionCall", call?.Kind);
        Assert.AreEqual(function.Key, call?.Text);
    }

    [TestMethod]
    public void ANameWrittenWithItsTableOrSchemaAndTableIsThatColumn()
    {
        // A name is read exactly, spaces included (G-471), so "k . b" is not k.b; ExpressionAstReader writes names without spaces around the dots.
        var bound = BindCheck(Simple(ExpressionNode.Identifier("k.b"), ExpressionNode.Identifier("app.k.b")));

        var check = bound.Constraints["app.k.kc"].CheckExpressionNode!;
        foreach (var identifier in check.Children)
        {
            Assert.AreEqual("app.k.b", identifier.Text);
            Assert.AreEqual("app.k", identifier.Children.Single().Text);
        }

        Assert.IsEmpty(bound.Diagnostics);
    }

    [TestMethod]
    public void AQualifiedNameOfAColumnTheTableLacksDoesNotStopTheBinding()
    {
        var bound = BindCheck(ExpressionNode.Identifier("k.nope"));

        Assert.IsNotNull(bound.Constraints["app.k.kc"].CheckExpressionNode);
    }

    [TestMethod]
    [DataRow("zz.y", "references unresolved identifier 'zz.y'")]
    [DataRow("app.zz.b", "references unresolved identifier 'app.zz.b'")]
    [DataRow("app.k.nope", "references unresolved identifier 'app.k.nope'")]
    [DataRow("db.app.k.b", "contains malformed identifier 'db.app.k.b'")]
    [DataRow(" ", "contains an empty identifier expression")]
    public void ANameThatCannotBeBoundIsAnError(string name, string says)
    {
        var diagnostic = BindCheck(ExpressionNode.Identifier(name)).Diagnostics.Single();

        Assert.AreEqual($"Constraint 'app.k.kc' {says}.", diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
    }

    [TestMethod]
    public void AMissingColumnIsReported()
        => CollectionAssert.AreEqual(
            new[] { "Constraint 'app.k.kc' references missing column 'nope'." },
            BindCheck(ExpressionNode.Identifier("nope")).Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());

    [TestMethod]
    public void AMissingFunctionIsReportedAfterWhatWasReportedBefore()
    {
        var model = Build(Schema);
        var earlier = SemanticDiagnostics.Warning("earlier", null, "test");
        model = EditConstraint(model, "app.k.kc", constraint => constraint with { CheckExpressionNode = ExpressionNode.FunctionCall("app.nofn", [ExpressionNode.Identifier("b")]) });

        var bound = new ExpressionSemanticBindingPass().Execute(model with { Diagnostics = [earlier] });

        CollectionAssert.AreEqual(new[] { "earlier", "Constraint 'app.k.kc' references missing function 'app.nofn'." }, bound.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
        Assert.AreEqual("app.k.b", bound.Constraints["app.k.kc"].CheckExpressionNode?.Children.Single().Text);
    }

    [TestMethod]
    public void ANodeWithNoKindOrAnUnknownKindIsReported()
    {
        CollectionAssert.AreEqual(
            new[] { "Constraint 'app.k.kc' contains a malformed expression node with no kind." },
            BindCheck(new ExpressionNode("", "x", [])).Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());

        var bound = BindCheck(new ExpressionNode("Weird", "w", [ExpressionNode.Identifier("b")]));

        CollectionAssert.AreEqual(new[] { "Constraint 'app.k.kc' contains unknown expression kind 'Weird'." }, bound.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray());
        Assert.AreEqual("app.k.b", bound.Constraints["app.k.kc"].CheckExpressionNode?.Children.Single().Text);
    }

    [TestMethod]
    public void AnOperatorsOperandsAreBound()
    {
        var bound = BindCheck(ExpressionNode.Operator(">", [ExpressionNode.Identifier("b"), ExpressionNode.Literal("0")]));

        Assert.IsEmpty(bound.Diagnostics);
        var check = bound.Constraints["app.k.kc"].CheckExpressionNode!;
        Assert.AreEqual("Operator", check.Kind);
        Assert.AreEqual("app.k.b", check.Children[0].Text);
        Assert.AreEqual("0", check.Children[1].Text);
    }

    [TestMethod]
    public void ANameInADefaultIsLeftAsWritten()
    {
        var model = Build(Schema);
        var table = model.Tables["app.d"];
        model = model with
        {
            Tables = new Dictionary<string, TableDefinition>(model.Tables, SqlIdentifiers.NameComparer)
            {
                [table.Key] = table with { Columns = [table.Columns.Single() with { DefaultExpressionNode = ExpressionNode.Identifier("nope") }] },
            },
        };

        var bound = new ExpressionSemanticBindingPass().Execute(model with { Diagnostics = [] });

        Assert.IsEmpty(bound.Diagnostics);
        Assert.AreEqual("nope", bound.Tables[table.Key].Columns.Single().DefaultExpressionNode?.Text);
    }

    [TestMethod]
    public void AColumnInAPredicateOfAMaterializedViewsIndexIsNotReported()
    {
        // The columns of a materialized view are its query's output columns, which are not modeled (G-171).
        var model = Build(Schema + "CREATE MATERIALIZED VIEW app.mv AS SELECT 1 AS a; CREATE INDEX mvi ON app.mv (a) WHERE a > 0;");

        var bound = new ExpressionSemanticBindingPass().Execute(model with { Diagnostics = [] });

        Assert.IsEmpty(bound.Diagnostics);
        Assert.AreEqual("a", bound.Indexes["app.mvi"].PredicateExpressionNode?.Children[0].Text);
    }

    [TestMethod]
    public void AViewWithNoQueryNodeIsLeftAlone()
    {
        var model = Build(Schema);
        model = model with
        {
            Views = new Dictionary<string, ViewDefinition>(model.Views, SqlIdentifiers.NameComparer) { ["app.v"] = model.Views["app.v"] with { SelectExpressionNode = null } },
        };

        var bound = new ExpressionSemanticBindingPass().Execute(model with { Diagnostics = [] });

        Assert.IsNull(bound.Views["app.v"].SelectExpressionNode);
        Assert.IsEmpty(bound.Diagnostics);
    }

    private static ExpressionNode Simple(params ExpressionNode[] children) => ExpressionNode.Simple(string.Empty, children);

    private static DatabaseModel BindCheck(ExpressionNode check)
    {
        var model = EditConstraint(Build(Schema), "app.k.kc", constraint => constraint with { CheckExpressionNode = check });
        return new ExpressionSemanticBindingPass().Execute(model with { Diagnostics = [] });
    }

    private static DatabaseModel EditConstraint(DatabaseModel model, string key, Func<ConstraintDefinition, ConstraintDefinition> edit)
        => model with { Constraints = new Dictionary<string, ConstraintDefinition>(model.Constraints, SqlIdentifiers.NameComparer) { [key] = edit(model.Constraints[key]) } };

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

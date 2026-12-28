// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// The type <see cref="OperandScope"/> gives an operator's operand (G-407, G-460): a routine's parameter by number only when the routine numbers them
/// and has one of that number; an unqualified name in a query as the one FROM item that has that column, or none when two have it or one is not a
/// table; a domain's <c>VALUE</c>; a table's column written bare, with the table's name, <c>NEW</c> or <c>OLD</c>, or schema and table; an array
/// column with its array marks. Anything else has no known type.
/// </summary>
[TestClass]
public sealed class OperandScopeTests
{
    private const string Schema = """
        CREATE SCHEMA app;
        CREATE TABLE app.p (id int, x int, arr int[], grid text[][]);
        CREATE TABLE app.q (x text, w int);
        CREATE DOMAIN app.mood AS text CHECK (VALUE <> '');
        CREATE FUNCTION app.r(n int, t text) RETURNS int LANGUAGE sql AS $$ SELECT 1 $$;
        """;

    private static readonly DatabaseModel Model = new SemanticPipeline().Execute([new PgQueryParser().Parse(Schema)]);

    [TestMethod]
    public void ARoutineWithNoSignatureKnowsNoParameter()
        => Assert.IsNull(OperandScope.ForRoutine(null).TypeOf(new OperatorOperand { Parameter = 1 }, Model, "app"));

    [TestMethod]
    public void AParameterIsTypedByItsNumberWhenTheRoutineHasOne()
    {
        var scope = OperandScope.ForRoutine(Signature());

        Assert.AreEqual("int4", scope.TypeOf(new OperatorOperand { Parameter = 1 }, Model, "app"));
        Assert.AreEqual("text", scope.TypeOf(new OperatorOperand { Parameter = 2 }, Model, "app"));
        Assert.IsNull(scope.TypeOf(new OperatorOperand { Parameter = 3 }, Model, "app"));
    }

    [TestMethod]
    public void AParameterIsNotTypedByNumberWhenTheRoutineDoesNotNumberThem()
    {
        var scope = OperandScope.ForRoutine(Signature(), numbersParameters: false);

        Assert.IsNull(scope.TypeOf(new OperatorOperand { Parameter = 1 }, Model, "app"));
        Assert.AreEqual("text", scope.TypeOf(Bare("t"), Model, "app"), "By name it is still known.");
    }

    [TestMethod]
    public void AnUnqualifiedNameInAQueryIsTheColumnOfTheOneItemThatHasIt()
    {
        var scope = OperandScope.None;

        Assert.AreEqual("int4", scope.TypeOf(Bare("x", P), Model, "app"));
        Assert.AreEqual("int4", scope.TypeOf(Bare("w", P, Q), Model, "app"));
        Assert.IsNull(scope.TypeOf(Bare("x", P, Q), Model, "app"), "Both tables have x.");
        Assert.IsNull(scope.TypeOf(Bare("x", null, P), Model, "app"), "A subquery's columns are not known.");
        Assert.IsNull(scope.TypeOf(Bare("relname", new QueryAstReader.Relation("pg_catalog", "pg_class")), Model, "app"));
        Assert.IsNull(scope.TypeOf(Bare("x", new QueryAstReader.Relation("app", "nope")), Model, "app"));
    }

    [TestMethod]
    public void ANameNoFromItemHasMayBeTheRoutinesParameter()
        => Assert.AreEqual("int4", OperandScope.ForRoutine(Signature()).TypeOf(Bare("n", P), Model, "app"));

    [TestMethod]
    public void ADomainsValueIsOfTheDomain()
    {
        var scope = OperandScope.ForDomain(Model.Types["app.mood"]);

        Assert.AreEqual("app.mood", scope.TypeOf(Bare("value"), Model, "app"));
        Assert.IsNull(scope.TypeOf(Bare("other"), Model, "app"));
    }

    [TestMethod]
    public void ATablesColumnIsKnownHoweverItIsWritten()
    {
        var scope = OperandScope.ForTable(Model.Tables["app.p"]);

        Assert.AreEqual("int4", scope.TypeOf(Bare("x"), Model, "app"));
        Assert.AreEqual("int4", scope.TypeOf(Parts("p", "x"), Model, "app"));
        Assert.AreEqual("int4", scope.TypeOf(Parts("new", "x"), Model, "app"));
        Assert.AreEqual("int4", scope.TypeOf(Parts("old", "x"), Model, "app"));
        Assert.AreEqual("int4", scope.TypeOf(Parts("app", "p", "x"), Model, "app"));
    }

    [TestMethod]
    public void AColumnOfAnotherTableOrNoneIsNotTheTables()
    {
        var scope = OperandScope.ForTable(Model.Tables["app.p"]);

        Assert.IsNull(scope.TypeOf(Parts("other", "p", "x"), Model, "app"));
        Assert.IsNull(scope.TypeOf(Parts("app", "q", "x"), Model, "app"));
        Assert.IsNull(scope.TypeOf(Parts("q", "x"), Model, "app"));
        Assert.IsNull(scope.TypeOf(Parts("db", "app", "p", "x"), Model, "app"));
        Assert.IsNull(scope.TypeOf(Parts("p", "nope"), Model, "app"));
        Assert.IsNull(scope.TypeOf(Bare("nope"), Model, "app"));
    }

    [TestMethod]
    public void ATableWithNoSchemaIsInPublic()
    {
        var scope = OperandScope.ForTable(Model.Tables["app.p"] with { SchemaName = null });

        Assert.AreEqual("int4", scope.TypeOf(Parts("public", "p", "x"), Model, "app"));
        Assert.IsNull(scope.TypeOf(Parts("app", "p", "x"), Model, "app"));
    }

    [TestMethod]
    public void AnArrayColumnKeepsItsArrayMarks()
    {
        var scope = OperandScope.ForTable(Model.Tables["app.p"]);

        Assert.AreEqual("int4[]", scope.TypeOf(Bare("arr"), Model, "app"));
        Assert.AreEqual("text[]", scope.TypeOf(Bare("grid"), Model, "app"));
    }

    private static readonly QueryAstReader.Relation P = new("app", "p");
    private static readonly QueryAstReader.Relation Q = new("app", "q");

    private static RoutineSignature Signature()
        => ((FunctionNode)Model.Functions.Values.Single(static function => function.Name == "r").DeclarationNode!).Signature!;

    private static OperatorOperand Bare(string name, params QueryAstReader.Relation?[] items)
        => new() { ColumnParts = [name], ScopeItems = items };

    private static OperatorOperand Parts(params string[] parts)
        => new() { ColumnParts = parts };
}

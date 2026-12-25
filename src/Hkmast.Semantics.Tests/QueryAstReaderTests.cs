// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="QueryAstReader"/> reads from a query's tree (G-460): the relations each kind of statement reads and writes, with the aliases each
/// introduces (<c>UPDATE ... FROM</c>, <c>DELETE ... USING</c>, <c>MERGE ... USING</c>, <c>TABLESAMPLE</c>), a subquery's or a join's alias hiding an
/// outer one of the same name, a <c>WITH</c> name in scope only for its statement, a qualified relation never taken for a <c>WITH</c> name, calls
/// inside a <c>CALL</c>'s arguments, cast types as PostgreSQL names them, and each operator operand's column as its scopes place it.
/// </summary>
[TestClass]
public sealed class QueryAstReaderTests
{
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("   ")]
    [DataRow("not a tree")]
    public void NoTreeReadsNothing(string? tree)
    {
        var references = QueryAstReader.Collect(tree);

        Assert.IsEmpty(references.Relations);
        Assert.IsEmpty(references.Columns);
        Assert.IsEmpty(references.Functions);
        Assert.IsEmpty(references.Types);
    }

    [TestMethod]
    public void ATruncatedTableIsARelation()
        => CollectionAssert.AreEqual(new[] { new QueryAstReader.Relation("app", "t") }, Body("TRUNCATE app.t").Relations.ToArray());

    [TestMethod]
    public void ACallsArgumentsAreRead()
        => CollectionAssert.AreEquivalent(new[] { "app.p", "app.g" }, ProcedureBody("CALL app.p(app.g(1))").Functions.ToArray());

    [TestMethod]
    public void ACastTypeIsNamedWithoutPgCatalog()
        => CollectionAssert.AreEqual(new[] { "int4", "app.mood" }, Query("SELECT 1::int, 'a'::app.mood").Types.ToArray());

    [TestMethod]
    public void AWithNameIsInScopeOnlyForItsStatement()
    {
        var references = Body("WITH t AS (SELECT 1 AS id) SELECT id FROM t; SELECT id FROM t;");

        CollectionAssert.AreEqual(new[] { new QueryAstReader.Relation(null, "t") }, references.Relations.ToArray());
    }

    [TestMethod]
    public void AQualifiedRelationIsNeverAWithName()
    {
        var references = Query("WITH t AS (SELECT 1 AS id) SELECT * FROM app.t, t");

        CollectionAssert.AreEqual(new[] { new QueryAstReader.Relation("app", "t") }, references.Relations.ToArray());
    }

    [TestMethod]
    public void AnUpdatesTargetAndFromItemsAreInScope()
    {
        var references = Body("UPDATE app.t AS u SET x = s.y FROM app.s AS s WHERE u.id = s.id");

        CollectionAssert.AreEquivalent(
            new[] { Column("app", "t", "u", "id"), Column("app", "s", "s", "y"), Column("app", "s", "s", "id") },
            references.Columns.ToArray());
    }

    [TestMethod]
    public void ADeletesTargetAndUsingItemsAreInScope()
    {
        var references = Body("DELETE FROM app.t AS d USING app.s AS s WHERE d.id = s.id");

        CollectionAssert.AreEquivalent(new[] { Column("app", "t", "d", "id"), Column("app", "s", "s", "id") }, references.Columns.ToArray());
    }

    [TestMethod]
    public void AMergesTargetAndSourceAreInScope()
    {
        var references = Body("MERGE INTO app.t AS m USING app.s AS s ON m.id = s.id WHEN MATCHED THEN UPDATE SET x = s.y");

        CollectionAssert.AreEquivalent(
            new[] { Column("app", "t", "m", "id"), Column("app", "s", "s", "id"), Column("app", "s", "s", "y") },
            references.Columns.ToArray());
        CollectionAssert.AreEquivalent(new[] { new QueryAstReader.Relation("app", "t"), new QueryAstReader.Relation("app", "s") }, references.Relations.ToArray());
    }

    [TestMethod]
    public void ASampledTablesAliasIsInScope()
        => CollectionAssert.AreEqual(new[] { Column("app", "t", "s", "id") }, Query("SELECT s.id FROM app.t AS s TABLESAMPLE SYSTEM (10)").Columns.ToArray());

    [TestMethod]
    public void AJoinsAliasHidesAnOuterNameOfTheSameName()
    {
        var references = Query("SELECT j.id FROM app.t j WHERE EXISTS (SELECT 1 FROM (app.a JOIN app.b USING (id)) AS j WHERE j.x > 0)");

        CollectionAssert.AreEqual(new[] { Column("app", "t", "j", "id") }, references.Columns.ToArray());
    }

    [TestMethod]
    public void ASubquerysAliasHidesAnOuterNameOfTheSameName()
    {
        var references = Query("SELECT s.id FROM app.t s WHERE EXISTS (SELECT 1 FROM (SELECT 1 AS x) AS s WHERE s.x > 0)");

        CollectionAssert.AreEqual(new[] { Column("app", "t", "s", "id") }, references.Columns.ToArray());
    }

    [TestMethod]
    public void AColumnQualifiedWithItsSchemaAndTableIsThatTables()
    {
        CollectionAssert.AreEqual(new[] { Column("app", "t", "app.t", "id") }, Query("SELECT app.t.id FROM app.t").Columns.ToArray());
        CollectionAssert.AreEqual(new[] { Column("app", "t", "app.t", "id") }, Query("SELECT app.t.id FROM app.t AS t").Columns.ToArray());
    }

    [TestMethod]
    public void AThreePartColumnOfNoItemInScopeDoesNotStopTheRead()
    {
        // PostgreSQL refuses both (no FROM item app.t); the reader still reads what is written, and does not fail.
        CollectionAssert.AreEqual(new[] { Column("app", "t", "app.t", "id") }, Query("SELECT app.t.id FROM app.u").Columns.ToArray());
        CollectionAssert.AreEqual(new[] { Column("app", "t", "app.t", "x") }, Query("SELECT app.t.x FROM (SELECT 1 AS x) AS t").Columns.ToArray());
    }

    [TestMethod]
    public void AnOperandQualifiedWithSchemaAndTableNamesThatRelation()
    {
        var left = Query("SELECT 1 FROM app.t WHERE app.t.x === 1").OperatorUses.Single().Left;

        CollectionAssert.AreEqual(new[] { "app", "t", "x" }, left?.ColumnParts?.ToArray());
        Assert.AreEqual(new QueryAstReader.Relation("app", "t"), left?.Relation);
    }

    [TestMethod]
    public void AnOperandQualifiedByANameNoScopeHasIsKeptForItsOwnTable()
    {
        // NEW.x in a rule's action, or t.x in a table's expression: no FROM item is named so, and the operand's table may still place it.
        var left = Query("SELECT 1 WHERE new.x === 1").OperatorUses.Single().Left;

        CollectionAssert.AreEqual(new[] { "new", "x" }, left?.ColumnParts?.ToArray());
        Assert.IsNull(left?.Relation);
    }

    [TestMethod]
    public void AnOperandOfASubqueryHasNoKnownColumn()
    {
        var left = Query("SELECT 1 FROM (SELECT 1 AS x) AS s WHERE s.x === 1").OperatorUses.Single().Left;

        Assert.AreSame(OperatorOperand.Unknown, left);
    }

    private static QueryAstReader.Column Column(string schema, string table, string qualifier, string name)
        => new(new QueryAstReader.Relation(schema, table), qualifier, name);

    private static QueryAstReader.References Query(string query)
        => QueryAstReader.Collect(new PgQueryParser().Parse($"CREATE VIEW v AS {query};").Nodes.OfType<ViewNode>().Single().QueryAst);

    private static QueryAstReader.References Body(string body)
        => QueryAstReader.Collect(new PgQueryParser().Parse($"CREATE FUNCTION f() RETURNS void LANGUAGE sql AS $$ {body} $$;").Nodes.OfType<FunctionNode>().Single().BodyAst);

    private static QueryAstReader.References ProcedureBody(string body)
        => QueryAstReader.Collect(new PgQueryParser().Parse($"CREATE PROCEDURE p() LANGUAGE sql AS $$ {body} $$;").Nodes.OfType<ProcedureNode>().Single().BodyAst);
}

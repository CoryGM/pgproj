// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="QueryBodyBindingPass"/> binds (G-460): an unqualified relation off the search path is the owner's schema's, else any schema's that has
/// it; a catalog relation is never a project table of the same name; a rule on a relation the project lacks keeps that relation as written; a
/// procedure's <c>$n</c> is typed by its parameters only when it has no <c>OUT</c> parameter; an aggregate's sort operator is matched by its argument
/// type on both sides.
/// </summary>
[TestClass]
public sealed class QueryBodyBindingPassTests
{
    [TestMethod]
    public void ItsArgumentsAreChecked()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new QueryBodyBindingPass().Execute(null!, []));
        Assert.ThrowsExactly<ArgumentNullException>(() => new QueryBodyBindingPass().Execute(DatabaseModel.Empty, null!));
    }

    [TestMethod]
    public void ARelationOffTheSearchPathIsTheOwnersSchemasThenAnySchemas()
    {
        var model = Build("""
            CREATE SCHEMA app;
            CREATE SCHEMA other;
            CREATE TABLE app.t (id int);
            CREATE TABLE other.u (id int);
            CREATE TABLE other.w (id int);
            CREATE TABLE app.w (id int);
            CREATE VIEW app.v1 AS SELECT t.id FROM t;
            CREATE VIEW app.v2 AS SELECT u.id FROM u;
            CREATE VIEW app.v3 AS SELECT w.id FROM w;
            """);

        CollectionAssert.AreEqual(new[] { "app.t" }, model.Views["app.v1"].ReferencedTables.ToArray());
        CollectionAssert.AreEqual(new[] { "app.t.id" }, model.Views["app.v1"].ReferencedColumns.ToArray());
        CollectionAssert.AreEqual(new[] { "other.u" }, model.Views["app.v2"].ReferencedTables.ToArray());
        CollectionAssert.AreEqual(new[] { "app.w" }, model.Views["app.v3"].ReferencedTables.ToArray());
        CollectionAssert.AreEqual(new[] { "app.w.id" }, model.Views["app.v3"].ReferencedColumns.ToArray());
    }

    [TestMethod]
    public void ACatalogRelationIsNotAProjectTableOfTheSameName()
    {
        // pg_catalog is searched before public, so pg_class is the catalog's even with a public.pg_class in the project.
        var model = Build("""
            CREATE TABLE public.pg_class (relname text);
            CREATE VIEW public.pv AS SELECT c.relname FROM pg_class c;
            """);

        Assert.IsEmpty(model.Views["public.pv"].ReferencedTables);
        Assert.IsEmpty(model.Views["public.pv"].ReferencedColumns);
    }

    [TestMethod]
    public void ARuleOnARelationTheProjectLacksKeepsItAsWritten()
    {
        var model = Build("""
            CREATE SCHEMA app;
            CREATE TABLE app.log (id int);
            CREATE RULE r AS ON INSERT TO app.nope DO ALSO INSERT INTO app.log VALUES (1);
            """);

        CollectionAssert.AreEquivalent(new[] { "app.nope", "app.log" }, model.Rules.Values.Single().ReferencedTables.ToArray());
    }

    private const string Operators = """
        CREATE SCHEMA app;
        CREATE FUNCTION app.ii(int, int) RETURNS bool LANGUAGE sql AS $$ SELECT true $$;
        CREATE FUNCTION app.ti(text, int) RETURNS bool LANGUAGE sql AS $$ SELECT true $$;
        CREATE FUNCTION app.it(int, text) RETURNS bool LANGUAGE sql AS $$ SELECT true $$;
        CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = int, FUNCTION = app.ii);
        CREATE OPERATOR app.=== (LEFTARG = text, RIGHTARG = int, FUNCTION = app.ti);
        CREATE OPERATOR app.=== (LEFTARG = int, RIGHTARG = text, FUNCTION = app.it);
        """;

    [TestMethod]
    public void AProceduresParametersAreNumberedOnlyWhenItHasNoOutParameter()
    {
        // In a procedure, $n counts the OUT parameters too (G-407), so with one the numbers say nothing of the operands' types.
        var model = Build(Operators + """
            CREATE PROCEDURE app.pr(a int, b text) LANGUAGE sql AS $$ SELECT $1 OPERATOR(app.===) $2 $$;
            CREATE PROCEDURE app.po(a int, OUT b text) LANGUAGE sql AS $$ SELECT $1 OPERATOR(app.===) $2 $$;
            """);

        Assert.HasCount(1, model.Procedures.Values.Single(static procedure => procedure.Name == "pr").ReferencedOperators);
        Assert.HasCount(3, model.Procedures.Values.Single(static procedure => procedure.Name == "po").ReferencedOperators);
    }

    [TestMethod]
    public void AnAggregatesSortOperatorTakesItsArgumentTypeOnBothSides()
    {
        var model = Build(Operators + """
            CREATE AGGREGATE app.mx(int) (SFUNC = int4larger, STYPE = int, SORTOP = OPERATOR(app.===));
            CREATE AGGREGATE app.my(int) (SFUNC = int4larger, STYPE = int);
            CREATE PROCEDURE app.pr(a int, b int) LANGUAGE sql AS $$ SELECT $1 OPERATOR(app.===) $2 $$;
            """);

        var sortOperator = model.Aggregates.Values.Single(static aggregate => aggregate.Key.Contains("mx", StringComparison.Ordinal)).ReferencedOperators;
        CollectionAssert.AreEqual(model.Procedures.Values.Single().ReferencedOperators.ToArray(), sortOperator.ToArray());
        Assert.HasCount(1, sortOperator);
        Assert.IsEmpty(model.Aggregates.Values.Single(static aggregate => aggregate.Key.Contains("my", StringComparison.Ordinal)).ReferencedOperators);
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-470: a column in a <c>CHECK</c>, an index key, an index expression or an index predicate is looked up only in its own table, as in PostgreSQL. A name the table
/// lacks was bound to another table's column of that name, or dropped, and build accepted what PostgreSQL refuses (<c>column "x" does not exist</c>); a qualifier
/// matched the table ignoring case (<c>missing FROM-clause entry for table "T"</c>); and an index on a table missing from its schema was bound to a table of the same
/// name in another schema. The table itself (a whole-row reference), the table's own name or schema-qualified name as a qualifier, and a system column stay valid.
/// </summary>
[TestClass]
public sealed class OwnTableColumnTests
{
    [TestMethod]
    public void ACheckColumnThatOnlyAnotherTableHasIsMissing()
    {
        var model = Build("CREATE SCHEMA app; CREATE TABLE app.p (id int PRIMARY KEY, x int); CREATE TABLE app.q (x int); CREATE TABLE app.c (id int CHECK (x > 0));");

        var error = model.Diagnostics.Single();
        Assert.AreEqual("Constraint 'app.c.c_x_check' references missing column 'x'.", error.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, error.Severity);
        Assert.IsEmpty(model.Constraints["app.c.c_x_check"].ResolvedColumns);
    }

    [TestMethod]
    public void ACheckColumnQualifiedByAnotherNameIsNotReadAsAType()
    {
        var model = Build("CREATE SCHEMA app; CREATE TYPE app.mood AS ENUM ('a'); CREATE TABLE app.m (m app.mood, CONSTRAINT k CHECK (zz.mood IS NOT NULL));");

        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains("'zz.mood'", StringComparison.Ordinal)), Describe(model));
        Assert.AreEqual("zz.mood", model.Constraints["app.m.k"].CheckExpressionNode?.Children.Single(static child => child.Kind == "Identifier").Text);
    }

    [TestMethod]
    [DataRow("CREATE INDEX i ON public.t (nope);")]
    [DataRow("CREATE INDEX i ON public.t ((nope + 1));")]
    [DataRow("CREATE INDEX i ON public.t ((t.nope));")]
    [DataRow("CREATE INDEX i ON public.t (a) WHERE nope > 0;")]
    public void AnIndexColumnTheTableLacksIsMissing(string index)
    {
        var model = Build("CREATE TABLE public.t (a int); CREATE TABLE public.o (nope int); " + index);

        var error = model.Diagnostics.Single();
        Assert.AreEqual("Index 'public.i' references missing column 'nope'.", error.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, error.Severity);
        Assert.IsFalse(model.Indexes["public.i"].ResolvedColumns.Any(static column => column.Key == "public.o.nope"));
    }

    [TestMethod]
    public void AnIndexQualifierMustNameItsTableWithTheSameCase()
    {
        var model = Build("CREATE TABLE public.t (a int); CREATE INDEX i ON public.t ((\"T\".a));");

        Assert.AreEqual("Index 'public.i' references missing column 'T.a'.", model.Diagnostics.Single().Message);
        Assert.IsEmpty(model.Indexes["public.i"].ResolvedColumns);
    }

    [TestMethod]
    public void AnIndexOnATableMissingFromItsSchemaIsNotBoundToOneInAnotherSchema()
    {
        var model = Build("CREATE SCHEMA b; CREATE TABLE b.u (a int); CREATE INDEX i ON public.u (a);");

        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Message == "Index 'public.i' references missing owning table 'u'."), Describe(model));
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Message.Contains("b.u", StringComparison.Ordinal)), Describe(model));
        Assert.IsEmpty(model.Indexes["public.i"].ResolvedColumns);
    }

    [TestMethod]
    public void TheTableItselfItsQualifiedNamesAndSystemColumnsAreValid()
    {
        var model = Build("""
            CREATE TABLE public.t (a int, CHECK (t IS NOT NULL), CHECK (t.a > 0), CHECK (public.t.a > 0), CHECK (tableoid <> 0));
            CREATE INDEX i1 ON public.t ((t IS NOT NULL));
            CREATE INDEX i2 ON public.t ((t.a + 1)) WHERE public.t.a > 0;
            CREATE TABLE public."T" (a int, CHECK ("T".a > 0));
            CREATE INDEX i3 ON public."T" (("T".a));
            """);

        Assert.IsEmpty(model.Diagnostics, Describe(model));
        CollectionAssert.AreEqual(new[] { "public.t.a" }, model.Indexes["public.i2"].ResolvedColumns.Select(static column => column.Key).ToArray());
        CollectionAssert.AreEqual(new[] { "public.T.a" }, model.Indexes["public.i3"].ResolvedColumns.Select(static column => column.Key).ToArray());
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], schemas: ["public", "app", "b"]);

    private static string Describe(DatabaseModel model) => string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => $"{diagnostic.Severity} {diagnostic.Source}: {diagnostic.Message}"));
}

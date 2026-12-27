using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-457: a column a CHECK names with its own table (<c>t.a</c>, <c>public.t.a</c>) is read as the column, as PostgreSQL stores it: the tables and columns it uses
/// are those of the same check written without the table, a quoted table's name binds, and the text kept for deployment is as written.
/// </summary>
[TestClass]
public sealed class OwnTableQualifierSemanticsTests
{
    [TestMethod]
    [DataRow("t.a > 0 AND t.b <> ''")]
    [DataRow("public.t.a > 0 AND public.t.b <> ''")]
    public void ACheckReadsTheSameColumnsAsWrittenWithoutTheTable(string qualified)
    {
        var plain = Check("CREATE TABLE public.t (id int PRIMARY KEY, a int, b text, CONSTRAINT k CHECK (a > 0 AND b <> ''));");
        var named = Check($"CREATE TABLE public.t (id int PRIMARY KEY, a int, b text, CONSTRAINT k CHECK ({qualified}));");

        CollectionAssert.AreEqual(plain.ReferencedTables.ToArray(), named.ReferencedTables.ToArray());
        CollectionAssert.AreEqual(plain.ReferencedColumns.ToArray(), named.ReferencedColumns.ToArray());
        Assert.AreEqual(plain.NormalizedCheckExpression, named.NormalizedCheckExpression);
        Assert.AreEqual(qualified, named.RawCheckExpression, "What is deployed is as written.");
    }

    [TestMethod]
    public void AQuotedTablesNameBindsInItsCheck()
    {
        // It failed the build: "references unresolved identifier".
        var model = Build("CREATE TABLE public.\"T\" (id int PRIMARY KEY, a int, CONSTRAINT k CHECK (\"T\".a > 0));");

        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error), string.Join("\n", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [TestMethod]
    public void ACopyOfATableWhoseExpressionsNameItBuilds()
    {
        // G-497: "Constraint 'public.x.k' references unresolved identifier 'p.c'" and "Index 'public.x_c_idx' references missing column 'p.c'".
        var model = Build("""
            CREATE TABLE public.p (a int, c int CONSTRAINT k CHECK (p.c > 0));
            CREATE INDEX i ON public.p (c) WHERE p.c > 0;
            CREATE TABLE public.x (LIKE public.p INCLUDING ALL);
            """);

        Assert.IsEmpty(model.Diagnostics, string.Join("\n", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [TestMethod]
    public void AnUnnamedCheckIsNamedAfterTheColumn()
    {
        Assert.AreEqual("t_a_check", Check("CREATE TABLE public.t (id int PRIMARY KEY, a int CHECK (t.a > 0));").Name, "As PostgreSQL names it.");
    }

    private static ConstraintDefinition Check(string sql)
        => Build(sql).Constraints.Values.Single(static constraint => string.Equals(constraint.ConstraintType, "CHECK", StringComparison.OrdinalIgnoreCase));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

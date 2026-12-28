using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-457: an expression of a table's own that names a column with the table (<c>t.a</c>) or with its schema and the table (<c>public.t.a</c>) is the same expression
/// written without them, as PostgreSQL stores it, in each place PostgreSQL accepts it; a genuine change to it is still reported.
/// </summary>
[TestClass]
public sealed class OwnTableQualifierDiffTests
{
    private const string Table = "CREATE TYPE public.st AS ENUM ('x', 'y');\nCREATE TABLE public.t (id int PRIMARY KEY, a int, b text, s public.st, r int4range);\n";

    [TestMethod]
    [DataRow("ALTER TABLE public.t ADD CONSTRAINT k CHECK (a > 0 AND b <> '');", "ALTER TABLE public.t ADD CONSTRAINT k CHECK (t.a > 0 AND public.t.b <> '');")]
    [DataRow("CREATE INDEX i ON public.t (a) WHERE a > 0;", "CREATE INDEX i ON public.t (a) WHERE t.a > 0;")]
    [DataRow("CREATE INDEX i ON public.t ((a + 1), lower(b));", "CREATE INDEX i ON public.t ((t.a + 1), lower(public.t.b));")]
    [DataRow("ALTER TABLE public.t ADD CONSTRAINT x EXCLUDE USING gist (r WITH &&) WHERE (a > 0);", "ALTER TABLE public.t ADD CONSTRAINT x EXCLUDE USING gist (r WITH &&) WHERE (t.a > 0);")]
    [DataRow("CREATE POLICY p ON public.t USING (a = 1) WITH CHECK (a = 2);", "CREATE POLICY p ON public.t USING (t.a = 1) WITH CHECK (public.t.a = 2);")]
    [DataRow("CREATE STATISTICS st ON (a + 1), b FROM public.t;", "CREATE STATISTICS st ON (t.a + 1), b FROM public.t;")]
    [DataRow("CREATE PUBLICATION pub FOR TABLE public.t WHERE (a > 0);", "CREATE PUBLICATION pub FOR TABLE public.t WHERE (t.a > 0);")]
    public void ANameWithTheTableIsNoChange(string plain, string qualified)
    {
        AssertNoChange(Table + plain, Table + qualified);
    }

    [TestMethod]
    public void AGeneratedColumnOrPartitionKeyNamingItsTableIsNoChange()
    {
        AssertNoChange(
            "CREATE TABLE public.g (a int, b int GENERATED ALWAYS AS (a * 2) STORED);\nCREATE TABLE public.p (a int) PARTITION BY RANGE ((a + 1));",
            "CREATE TABLE public.g (a int, b int GENERATED ALWAYS AS (g.a * 2) STORED);\nCREATE TABLE public.p (a int) PARTITION BY RANGE ((public.p.a + 1));");
    }

    [TestMethod]
    public void AQuotedTableIsNoChange()
    {
        AssertNoChange(
            "CREATE TABLE public.\"T\" (id int PRIMARY KEY, a int, CONSTRAINT k CHECK (a > 0));",
            "CREATE TABLE public.\"T\" (id int PRIMARY KEY, a int, CONSTRAINT k CHECK (\"T\".a > 0));");
    }

    [TestMethod]
    [DataRow("ALTER TABLE public.t ADD CONSTRAINT k CHECK (t.a > 0);", "ALTER TABLE public.t ADD CONSTRAINT k CHECK (t.a > 1);")]
    [DataRow("ALTER TABLE public.t ADD CONSTRAINT k CHECK (a > 0);", "ALTER TABLE public.t ADD CONSTRAINT k CHECK (t.b <> '');")]
    [DataRow("CREATE INDEX i ON public.t (a) WHERE t.a > 0;", "CREATE INDEX i ON public.t (a) WHERE a > 1;")]
    [DataRow("CREATE INDEX i ON public.t ((t.a + 1));", "CREATE INDEX i ON public.t ((t.a + 2));")]
    [DataRow("CREATE POLICY p ON public.t USING (t.a = 1);", "CREATE POLICY p ON public.t USING (a = 2);")]
    [DataRow("CREATE STATISTICS st ON (t.a + 1), b FROM public.t;", "CREATE STATISTICS st ON (t.a + 2), b FROM public.t;")]
    [DataRow("CREATE PUBLICATION pub FOR TABLE public.t WHERE (t.a > 0);", "CREATE PUBLICATION pub FOR TABLE public.t WHERE (a > 1);")]
    public void AChangedExpressionIsStillReported(string before, string after)
    {
        Assert.IsNotEmpty(new DiffEngine().Diff(Build(Table + before), Build(Table + after)).Modified);
    }

    [TestMethod]
    public void AChangedGeneratedColumnOrPartitionKeyIsStillReported()
    {
        Assert.IsNotEmpty(new DiffEngine().Diff(Build("CREATE TABLE public.g (a int, b int GENERATED ALWAYS AS (g.a * 2) STORED);"), Build("CREATE TABLE public.g (a int, b int GENERATED ALWAYS AS (g.a * 3) STORED);")).Modified);
        Assert.IsNotEmpty(new DiffEngine().Diff(Build("CREATE TABLE public.p (a int) PARTITION BY RANGE ((p.a + 1));"), Build("CREATE TABLE public.p (a int) PARTITION BY RANGE ((p.a + 2));")).Modified);
    }

    private static void AssertNoChange(string first, string second)
    {
        var changes = new DiffEngine().Diff(Build(first), Build(second));
        Assert.IsEmpty(changes.Modified, string.Join("\n", changes.Modified.SelectMany(static change => change.Details.Select(detail => $"{change.NodeId} {detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}"))));
        Assert.IsEmpty(new DiffEngine().Diff(Build(second), Build(first)).Modified);
        Assert.IsEmpty(new DiffEngine().Diff(Build(second), Build(second)).Modified);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-492: a statement about a column the table does not have is an error at the statement, as PostgreSQL refuses it (<c>column "z" of relation "t" does not
/// exist</c>, each form checked on PostgreSQL 18). It was a warning, "... is ignored", at the table or nowhere.
/// </summary>
[TestClass]
public sealed class MissingColumnStatementTests
{
    private const string Partitioned = "CREATE TABLE public.gp (a int) PARTITION BY LIST (a);\n";
    private const string Child = "CREATE TABLE public.ip (a int); CREATE TABLE public.ic () INHERITS (public.ip);\n";
    private const string Plain = "CREATE TABLE public.t (a int);\n";

    [TestMethod]
    [DataRow(Partitioned, "CREATE TABLE public.gp1 PARTITION OF public.gp (z DEFAULT 1) FOR VALUES IN (1);", "PARTITION OF list of public.gp1, DEFAULT of z: table public.gp1 has no column z.")]
    [DataRow(Partitioned, "CREATE TABLE public.gp2 PARTITION OF public.gp (CONSTRAINT zz NOT NULL z) FOR VALUES IN (2);", "NOT NULL on public.gp2.z: table public.gp2 has no column z.")]
    [DataRow(Child, "ALTER TABLE ONLY public.ic ALTER COLUMN z SET DEFAULT 1;", "ALTER TABLE public.ic ALTER COLUMN z SET/DROP DEFAULT: table public.ic has no column z.")]
    [DataRow(Child, "ALTER TABLE public.ic ADD CONSTRAINT zn NOT NULL z;", "NOT NULL on public.ic.z: table public.ic has no column z.")]
    [DataRow(Child, "COMMENT ON COLUMN public.ic.z IS 'x';", "COMMENT ON COLUMN public.ic.z: table public.ic has no column z.")]
    [DataRow(Plain, "ALTER TABLE public.t ALTER COLUMN z SET DEFAULT 1;", "ALTER TABLE public.t ALTER COLUMN z SET/DROP DEFAULT: table public.t has no column z.")]
    [DataRow(Plain, "ALTER TABLE public.t ADD CONSTRAINT pzn NOT NULL z;", "NOT NULL on public.t.z: table public.t has no column z.")]
    [DataRow(Plain, "ALTER TABLE public.t ALTER COLUMN z SET STORAGE PLAIN;", "ALTER TABLE public.t ALTER COLUMN z SET STORAGE: table public.t has no column z.")]
    public void AMissingColumnIsAnErrorAtItsStatement(string tables, string statement, string message)
    {
        // Act: the statement is on line 1 of its own file.
        var model = Build(tables, "\n\n" + statement);

        // Assert
        var diagnostic = model.Diagnostics.Single();
        Assert.AreEqual(message, diagnostic.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, diagnostic.Severity);
        Assert.AreEqual("/b.sql", diagnostic.Location?.FilePath);
        Assert.AreEqual(3, diagnostic.Location?.Line);
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.t (a int);", "ALTER TABLE public.t ALTER COLUMN z SET DEFAULT 1;", "ALTER TABLE public.t ADD COLUMN z int;", DisplayName = "added in a file read later")]
    [DataRow("CREATE TABLE public.s (z int);", "ALTER TABLE public.t ALTER COLUMN z SET DEFAULT 1;", "CREATE TABLE public.t (LIKE public.s);", DisplayName = "copied by LIKE")]
    [DataRow("CREATE TYPE public.c AS (z int);", "ALTER TABLE public.t ALTER COLUMN z SET DEFAULT 1;", "CREATE TABLE public.t OF public.c;", DisplayName = "a composite type's")]
    [DataRow("CREATE TABLE public.g (z int); CREATE TABLE public.p () INHERITS (public.g);", "ALTER TABLE public.t ALTER COLUMN z SET DEFAULT 1;", "CREATE TABLE public.t () INHERITS (public.p);", DisplayName = "a grandparent's")]
    public void AColumnTheTableGetsAnotherWayIsFound(params string[] files)
    {
        var model = Build(files);

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.AreEqual("1", model.Tables["public.t"].Columns.Single(static column => column.Name == "z").RawDefaultExpression);
    }

    [TestMethod]
    [DataRow("CREATE VIEW public.v AS SELECT 1 AS z; CREATE TABLE public.t (LIKE public.v);", DisplayName = "LIKE a view")]
    [DataRow("CREATE TABLE public.t () INHERITS (other.p);", DisplayName = "a parent of another project")]
    public void ATableWhoseColumnsAreNotAllKnownIsOnlyWarnedAbout(string table)
    {
        var model = Build(table, "ALTER TABLE public.t ALTER COLUMN z SET DEFAULT 1;");

        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Message.StartsWith("ALTER TABLE public.t ALTER COLUMN z", StringComparison.Ordinal)
            && diagnostic.Severity == SemanticDiagnosticSeverity.Warning));
    }

    private static DatabaseModel Build(params string[] files)
        => new SemanticPipeline().Execute([.. files.Select(static (sql, index) => new PgQueryParser().Parse(sql) with { FilePath = $"/{(char)('a' + index)}.sql" })], ["public"]);
}

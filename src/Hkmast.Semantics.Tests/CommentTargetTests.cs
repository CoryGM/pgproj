using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-475: a <c>COMMENT ON TABLE</c>, <c>COLUMN</c>, or <c>INDEX</c> whose target the project does not have is reported, as PostgreSQL refuses it, instead of
/// being passed over: an error in the project's schemas, a warning outside them. A target that is there, by any of the routes PostgreSQL allows, is not.
/// </summary>
[TestClass]
public sealed class CommentTargetTests
{
    private const string File = "/project/sql/comments.sql";

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = File }], schemas ?? ["public"]);

    private static string[] Messages(DatabaseModel model)
        => model.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();

    [TestMethod]
    [DataRow("COMMENT ON COLUMN public.t.zz IS 'x';", "COMMENT ON COLUMN public.t.zz: table public.t has no column zz.")]
    [DataRow("COMMENT ON COLUMN public.missing.c IS 'x';", "COMMENT ON COLUMN public.missing.c: the project has no table, view, or composite type public.missing.")]
    [DataRow("COMMENT ON TABLE public.nope IS 'x';", "COMMENT ON TABLE public.nope: the project has no table of that name.")]
    [DataRow("COMMENT ON INDEX public.nothing IS 'x';", "COMMENT ON INDEX public.nothing: the project has no index of that name.")]
    [DataRow("COMMENT ON COLUMN public.t.\"A\" IS 'x';", "COMMENT ON COLUMN public.t.A: table public.t has no column A.")]
    public void AMissingTargetIsAnErrorAtTheComment(string comment, string expected)
    {
        var model = Build("CREATE TABLE public.t (a int);\n" + comment);

        var report = model.Diagnostics.Single();
        Assert.AreEqual(expected, report.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, report.Severity);
        Assert.AreEqual(nameof(CommentTargetCheck), report.Source);
        Assert.AreEqual(2, report.Location?.Line);
    }

    [TestMethod]
    public void ATargetOutsideTheProjectsSchemasIsAWarning()
        => Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Build("CREATE TABLE public.t (a int); COMMENT ON COLUMN other.t.a IS 'x';").Diagnostics.Single().Severity);

    [TestMethod]
    public void AMissingTargetIsAWarningWhenTheProjectListsNoSchemas()
        => Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Build("CREATE TABLE public.t (a int); COMMENT ON COLUMN public.t.zz IS 'x';", schemas: []).Diagnostics.Single().Severity);

    [TestMethod]
    [DataRow("CREATE TABLE public.t (a int); COMMENT ON TABLE public.t IS 'x'; COMMENT ON COLUMN public.t.a IS 'x';")]
    [DataRow("CREATE TABLE public.t (a int); CREATE INDEX i ON public.t (a); COMMENT ON INDEX public.i IS 'x';")]
    [DataRow("CREATE TABLE public.t (a int PRIMARY KEY, b int UNIQUE); COMMENT ON INDEX public.t_pkey IS 'x'; COMMENT ON INDEX public.t_b_key IS 'x';")]
    [DataRow("CREATE TABLE public.b (x int); CREATE VIEW public.v AS SELECT x FROM public.b; COMMENT ON COLUMN public.v.x IS 'x';")]
    [DataRow("CREATE TABLE public.b (x int); CREATE MATERIALIZED VIEW public.m AS SELECT x FROM public.b; COMMENT ON COLUMN public.m.x IS 'x';")]
    [DataRow("CREATE TYPE public.c AS (x int); COMMENT ON COLUMN public.c.x IS 'x';")]
    [DataRow("CREATE TABLE public.p (a int); CREATE TABLE public.c () INHERITS (public.p); COMMENT ON COLUMN public.c.a IS 'x';")]
    [DataRow("CREATE TABLE public.p (a int) PARTITION BY LIST (a); CREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1); COMMENT ON COLUMN public.c.a IS 'x';")]
    [DataRow("CREATE TYPE public.c AS (x int); CREATE TABLE public.t (LIKE public.c); COMMENT ON COLUMN public.t.x IS 'x';")]
    [DataRow("CREATE TABLE public.t (a int); COMMENT ON COLUMN public.t.a IS 'x'; CREATE TABLE public.u (b int); COMMENT ON COLUMN public.u.b IS NULL;")]
    public void ATargetThatIsThereIsNotReported(string sql)
    {
        var model = Build(sql);

        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Source == nameof(CommentTargetCheck)), string.Join(" | ", Messages(model)));
    }

    [TestMethod]
    public void AColumnOfATableThatCopiesAViewIsNotReported()
    {
        var model = Build("CREATE TABLE public.b (x int); CREATE VIEW public.v AS SELECT x FROM public.b; CREATE TABLE public.t (LIKE public.v); COMMENT ON COLUMN public.t.x IS 'x';");

        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Source == nameof(CommentTargetCheck)), "its columns are not known, so the column may be there");
    }

    [TestMethod]
    public void AChildsMissingColumnKeepsItsOwnWarningAlone()
        => CollectionAssert.AreEqual(
            new[] { "COMMENT ON COLUMN public.c.zz: the table does not have that column, so the comment is ignored." },
            Messages(Build("CREATE TABLE public.p (a int); CREATE TABLE public.c () INHERITS (public.p); COMMENT ON COLUMN public.c.zz IS 'x';")));

    [TestMethod]
    public void TheCommentMayComeBeforeItsTableInAnotherFile()
    {
        var model = new SemanticPipeline().Execute(
            [new PgQueryParser().Parse("COMMENT ON COLUMN public.t.a IS 'x';") with { FilePath = "/a.sql" }, new PgQueryParser().Parse("CREATE TABLE public.t (a int);") with { FilePath = "/b.sql" }],
            ["public"]);

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", Messages(model)));
    }
}

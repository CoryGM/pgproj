using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: how a column renamed with <c>@renamed-from</c> (G-277) is carried into the live side's expressions and keys, found by mutation testing. In an
/// expression's text a renamed column's name is rewritten wherever it is a column, quoted or not, and nowhere else: not in a string literal (with a doubled
/// quote in it), not as a table qualifier, not as a function's name (with space before its parenthesis), not as part of a longer name. A rename the project
/// does not make (it keeps the old column), or one in another schema, is matched as <c>publish</c> matches it, and a quoted new name with any letter or digit
/// is read as the text reader records it.
/// </summary>
[TestClass]
public sealed class RenamedColumnTextTests
{
    [TestMethod]
    public void TheLiveCheckIsShownWithEachRenamedColumnRewrittenAndNothingElse()
    {
        const string live = """
            CREATE TABLE public.a (id int PRIMARY KEY, a int, code text, lower text, code2 int, _code int, code$x int, "we""ird" int,
                CONSTRAINT a_check CHECK (length(code) > 0 AND code <> 'it''s code' AND "code" <> 'x' AND a.code <> '' AND lower (lower) <> '' AND code2 > 0 AND _code > 0 AND code$x > 0 AND "we""ird" > 0 AND code <> 'end'));
            """;
        const string project = """
            CREATE TABLE public.a (id int PRIMARY KEY,
                -- @renamed-from: a
                aa int,
                -- @renamed-from: code
                sku text,
                -- @renamed-from: lower
                low2 text, code2 int, _code int, code$x int, "we""ird" int,
                CONSTRAINT a_check CHECK (length(sku) > 1));
            """;

        var detail = new DiffEngine().Diff(Build(live), Build(project)).Modified
            .Single(static change => change.NodeId == "public.a.a_check").Details
            .Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.CheckExpressionNode));

        Assert.AreEqual(
            "length(sku) > 0 AND sku <> 'it''s code' AND sku <> 'x' AND a.sku <> '' AND lower (low2) <> ''"
                + " AND code2 > 0 AND _code > 0 AND code$x > 0 AND \"we\"\"ird\" > 0 AND sku <> 'end'",
            detail.OldValue?.ToString());
    }

    [TestMethod]
    public void ARenamedFromTheProjectAlsoKeepsIsNotARename()
    {
        const string live = "CREATE TABLE public.t (id int, a int, CONSTRAINT t_check CHECK (a > 0));";
        const string project = "CREATE TABLE public.t (id int, a int,\n -- @renamed-from: a\n b int, CONSTRAINT t_check CHECK (a > 0));";

        var changes = new DiffEngine().Diff(Build(live), Build(project));

        Assert.IsFalse(changes.Modified.Any(static change => change.NodeKind == ChangeNodeKind.Constraint), Describe(changes));
    }

    [TestMethod]
    public void ARenameOfATableInOneSchemaLeavesTheSameTableInAnother()
    {
        const string other = "CREATE TABLE public.t (id int, code text, CONSTRAINT t_check CHECK (code <> ''));";
        const string live = "CREATE SCHEMA app; CREATE TABLE app.t (id int, code text); " + other;
        const string project = "CREATE SCHEMA app; CREATE TABLE app.t (id int,\n -- @renamed-from: code\n sku text); " + other;

        var changes = new DiffEngine().Diff(Build(live), Build(project));

        Assert.IsFalse(changes.Modified.Any(static change => change.NodeKind == ChangeNodeKind.Constraint), Describe(changes));
    }

    [TestMethod]
    [DataRow("\"co\"\"de\"", "co\"de", DisplayName = "one quote")]
    [DataRow("\"co\"\"\"\"de\"", "co\"\"de", DisplayName = "two quotes together")]
    public void AColumnWhoseNameHasADoubledQuoteIsRenamedInTheText(string quoted, string name)
    {
        var live = $"CREATE TABLE public.t (id int, {quoted} text, CONSTRAINT t_check CHECK ({quoted} <> '' AND id > 0));";
        var project = $"CREATE TABLE public.t (id int,\n -- @renamed-from: {name}\n sku text, CONSTRAINT t_check CHECK (sku <> '' AND id > 1));";

        var detail = new DiffEngine().Diff(Build(live), Build(project)).Modified
            .Single(static change => change.NodeId == "public.t.t_check").Details
            .Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.CheckExpressionNode));

        Assert.AreEqual("sku <> '' AND id > 0", detail.OldValue?.ToString());
    }

    [TestMethod]
    public void ARenameInAnotherSchemaTakesItsConstraintsAndIndexes()
    {
        const string live = "CREATE SCHEMA app; CREATE TABLE app.t (id int, code text, CONSTRAINT t_key UNIQUE (code)); CREATE INDEX t_code_idx ON app.t (code);";
        const string project = "CREATE SCHEMA app; CREATE TABLE app.t (id int,\n -- @renamed-from: code\n sku text, CONSTRAINT t_key UNIQUE (sku)); CREATE INDEX t_code_idx ON app.t (sku);";

        var changes = new DiffEngine().Diff(Build(live), Build(project));

        Assert.IsFalse(changes.Modified.Any(static change => change.NodeKind is ChangeNodeKind.Constraint or ChangeNodeKind.Index), Describe(changes));
        Assert.IsEmpty(changes.Added, Describe(changes));
        Assert.IsEmpty(changes.Removed, Describe(changes));
    }

    [TestMethod]
    public void AQuotedNewNameWithAnyLetterOrDigitIsRenamed()
    {
        var changes = new DiffEngine().Diff(
            Build("CREATE TABLE public.q (id int PRIMARY KEY, code text); CREATE INDEX q_idx ON public.q (lower(code));"
                + " ALTER TABLE public.q ADD CONSTRAINT q_check CHECK (code <> '');"),
            Build("CREATE TABLE public.q (id int PRIMARY KEY,\n -- @renamed-from: code\n \"Zone 09 a\" text); CREATE INDEX q_idx ON public.q (lower(\"Zone 09 a\"));"
                + " ALTER TABLE public.q ADD CONSTRAINT q_check CHECK (\"Zone 09 a\" <> '');"));

        Assert.IsFalse(changes.Modified.Any(static change => change.NodeKind is ChangeNodeKind.Index or ChangeNodeKind.Constraint), Describe(changes));
    }

    private static string Describe(ChangeSet changes)
        => string.Join("\n", changes.Modified.Select(static change => $"~ {change.NodeKind} {change.NodeId}: {string.Join("; ", change.Details.Select(static detail => $"{detail.PropertyName} {detail.OldValue} -> {detail.NewValue}"))}")
            .Concat(changes.Added.Select(static change => $"+ {change.NodeKind} {change.NodeId}"))
            .Concat(changes.Removed.Select(static change => $"- {change.NodeKind} {change.NodeId}")));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

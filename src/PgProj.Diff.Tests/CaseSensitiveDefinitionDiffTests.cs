using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-363: a publication's row filter, an aggregate's options, a rule without a server rendering, and a text search object's names were compared with letter case
/// ignored, so a change of case in a string literal or a quoted name, which changes the meaning, was never reported. Case is ignored now only where PostgreSQL
/// ignores it (keywords, unquoted names, which the parser has already folded).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CaseSensitiveDefinitionDiffTests
{
    private const string Tables = "CREATE TABLE public.t (id int PRIMARY KEY, status text, flag boolean, \"Flag\" boolean, n int); ";

    [TestMethod]
    [DataRow("WHERE (status = 'active')", "WHERE (status = 'Active')")]
    [DataRow("WHERE (flag)", "WHERE (\"Flag\")")]
    public void APublicationRowFilterChangedOnlyInCaseIsReported(string before, string after)
    {
        var diff = new DiffEngine().Diff(Build(Publication(before)), Build(Publication(after)));

        var modified = diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Publication);
        Assert.IsTrue(modified.Details.Any(static detail => detail.PropertyName == "Table:public.t:Filter"), string.Join("; ", modified.Details.Select(static d => d.PropertyName)));
    }

    [TestMethod]
    [DataRow("WHERE (status = 'active')", "where (STATUS = 'active')")]
    [DataRow("WHERE (flag)", "WHERE (FLAG)")]
    [DataRow("WHERE (\"Flag\" AND n > 0)", "where (\"Flag\" and N > 0)")]
    public void APublicationRowFilterWrittenInAnotherCaseOfKeywordsAndUnquotedNamesIsNoChange(string first, string second)
    {
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(Build(Publication(first)), Build(Publication(second)))));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(Build(Publication(second)), Build(Publication(first)))));
    }

    [TestMethod]
    public void AnAggregateInitialValueChangedOnlyInCaseIsReported()
    {
        var diff = new DiffEngine().Diff(Build(Aggregate("INITCOND = 'a'")), Build(Aggregate("INITCOND = 'A'")));

        var modified = diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Aggregate);
        Assert.IsTrue(modified.Details.Any(static detail => detail.PropertyName == "Option:initcond"), string.Join("; ", modified.Details.Select(static d => d.PropertyName)));
    }

    [TestMethod]
    public void AnAggregateFunctionNameThatOnlyQuotingSetsApartIsReported()
    {
        const string functions = "CREATE FUNCTION public.fin(text) RETURNS text LANGUAGE sql AS $$ SELECT $1 $$; "
            + "CREATE FUNCTION public.\"Fin\"(text) RETURNS text LANGUAGE sql AS $$ SELECT upper($1) $$; ";

        var diff = new DiffEngine().Diff(Build(functions + Aggregate("FINALFUNC = public.fin")), Build(functions + Aggregate("FINALFUNC = public.\"Fin\"")));

        var modified = diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Aggregate);
        Assert.IsTrue(modified.Details.Any(static detail => detail.PropertyName == "Option:finalfunc"), string.Join("; ", modified.Details.Select(static d => d.PropertyName)));
    }

    [TestMethod]
    public void AnAggregateWrittenWithKeywordsInAnotherCaseIsNoChange()
    {
        var first = Build(Aggregate("INITCOND = 'a', PARALLEL = SAFE, FINALFUNC = public.FIN", head: "CREATE FUNCTION public.fin(text) RETURNS text LANGUAGE sql AS $$ SELECT $1 $$; "));
        var second = Build(Aggregate("initcond = 'a', parallel = safe, finalfunc = fin", head: "CREATE FUNCTION public.fin(text) RETURNS text LANGUAGE sql AS $$ SELECT $1 $$; ").Replace("SFUNC = textcat, STYPE = text", "sfunc = TEXTCAT, stype = TEXT", StringComparison.Ordinal));

        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(first, second)));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(second, first)));
    }

    [TestMethod]
    [DataRow("ON INSERT TO public.t WHERE new.status = 'active' DO INSTEAD NOTHING", "ON INSERT TO public.t WHERE new.status = 'Active' DO INSTEAD NOTHING")]
    [DataRow("ON INSERT TO public.t WHERE new.flag DO INSTEAD NOTHING", "ON INSERT TO public.t WHERE new.\"Flag\" DO INSTEAD NOTHING")]
    public void ARuleChangedOnlyInCaseIsReportedWithoutARendering(string before, string after)
    {
        var diff = new DiffEngine().Diff(Build(Tables + "CREATE RULE r AS " + before + ";"), Build(Tables + "CREATE RULE r AS " + after + ";"));

        Assert.AreEqual(1, diff.Modified.Count(static change => change.NodeKind == ChangeNodeKind.Rule));
    }

    [TestMethod]
    public void ARuleWrittenWithKeywordsAndUnquotedNamesInAnotherCaseIsNoChangeWithoutARendering()
    {
        var first = Build(Tables + "CREATE RULE r AS ON INSERT TO public.t WHERE new.status = 'active' AND new.\"Flag\" DO INSTEAD NOTHING;");
        var second = Build(Tables + "create or replace rule R as on insert to PUBLIC.T where NEW.Status = 'active'   and new.\"Flag\"\n do instead nothing");

        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(first, second)));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(second, first)));
    }

    [TestMethod]
    public void ARuleWhoseLiteralOnlyDiffersInInnerWhiteSpaceIsReportedWithoutARendering()
    {
        var diff = new DiffEngine().Diff(
            Build(Tables + "CREATE RULE r AS ON INSERT TO public.t WHERE new.status = 'a b' DO INSTEAD NOTHING;"),
            Build(Tables + "CREATE RULE r AS ON INSERT TO public.t WHERE new.status = 'a  b' DO INSTEAD NOTHING;"));

        Assert.AreEqual(1, diff.Modified.Count(static change => change.NodeKind == ChangeNodeKind.Rule));
    }

    [TestMethod]
    public void ATextSearchMappingToADictionaryThatOnlyQuotingSetsApartIsReported()
    {
        const string head = "CREATE SCHEMA app; CREATE TEXT SEARCH DICTIONARY app.syn (TEMPLATE = simple); CREATE TEXT SEARCH DICTIONARY app.\"Syn\" (TEMPLATE = simple); "
            + "CREATE TEXT SEARCH CONFIGURATION app.cfg (PARSER = \"default\"); ";

        var diff = new DiffEngine().Diff(
            Build(head + "ALTER TEXT SEARCH CONFIGURATION app.cfg ADD MAPPING FOR word WITH app.syn;"),
            Build(head + "ALTER TEXT SEARCH CONFIGURATION app.cfg ADD MAPPING FOR word WITH app.\"Syn\";"));

        var modified = diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.TextSearchConfiguration);
        Assert.IsTrue(modified.Details.Any(static detail => detail.PropertyName == "Mapping:word"), string.Join("; ", modified.Details.Select(static d => d.PropertyName)));
    }

    [TestMethod]
    public void ATextSearchTemplateThatOnlyQuotingSetsApartIsReported()
    {
        var diff = new DiffEngine().Diff(
            Build("CREATE SCHEMA app; CREATE TEXT SEARCH DICTIONARY app.d (TEMPLATE = app.tpl);"),
            Build("CREATE SCHEMA app; CREATE TEXT SEARCH DICTIONARY app.d (TEMPLATE = app.\"Tpl\");"));

        var modified = diff.Modified.Single(static change => change.NodeKind == ChangeNodeKind.TextSearchDictionary);
        Assert.IsTrue(modified.Details.Any(static detail => detail.PropertyName == "Template"), string.Join("; ", modified.Details.Select(static d => d.PropertyName)));
    }

    [TestMethod]
    public void ATextSearchConfigurationWrittenInAnotherCaseOfUnquotedNamesIsNoChange()
    {
        var first = Build("CREATE SCHEMA app; CREATE TEXT SEARCH DICTIONARY app.syn (TEMPLATE = simple); CREATE TEXT SEARCH CONFIGURATION app.cfg (PARSER = \"default\"); ALTER TEXT SEARCH CONFIGURATION app.cfg ADD MAPPING FOR word WITH app.syn, simple;");
        var second = Build("CREATE SCHEMA APP; CREATE TEXT SEARCH DICTIONARY App.Syn (TEMPLATE = SIMPLE); CREATE TEXT SEARCH CONFIGURATION APP.CFG (PARSER = \"default\"); ALTER TEXT SEARCH CONFIGURATION app.CFG ADD MAPPING FOR WORD WITH APP.SYN, Simple;");

        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(first, second)));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(second, first)));
    }

    private static string Publication(string filter) => Tables + "CREATE PUBLICATION p FOR TABLE public.t " + filter + ";";

    private static string Aggregate(string options, string head = "")
        => head + "CREATE AGGREGATE public.cat(text) (SFUNC = textcat, STYPE = text, " + options + ");";

    private static bool IsEmpty(ChangeSet diff)
        => diff.Added.Count + diff.Removed.Count + diff.Modified.Count == 0;

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

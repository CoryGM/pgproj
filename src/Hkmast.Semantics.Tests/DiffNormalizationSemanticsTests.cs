// G-460 (package P2)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460: the comparison forms <see cref="SemanticDiffNormalizationPass"/> puts on the model, found by mutation testing: the order objects and sets are kept in, the
/// table and the column types an expression is canonicalized against (through domains and the search path), the casts a domain-over-domain CHECK leaves out, the
/// partner an operator links back to, and the names a text search configuration refers to.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DiffNormalizationSemanticsTests
{
    [TestMethod]
    public void ViewsAndRoutinesAreKeptInKeyOrder()
    {
        var model = Build(
            "create view public.vb as select 1 as z; create view public.va as select 1 as z;"
            + " create function public.fb() returns int language sql as 'select 1'; create function public.fa() returns int language sql as 'select 1';"
            + " create procedure public.pb() language sql as 'select 1'; create procedure public.pa() language sql as 'select 1';");

        CollectionAssert.AreEqual(new[] { "public.va", "public.vb" }, model.Views.Keys.ToArray());
        CollectionAssert.AreEqual(new[] { "public.fa()", "public.fb()" }, model.Functions.Keys.ToArray());
        CollectionAssert.AreEqual(new[] { "public.pa()", "public.pb()" }, model.Procedures.Keys.ToArray());
    }

    /// <summary>An unqualified <c>OWNED BY</c> table is the one the search path finds (G-283), else the first schema of the path; sequences keep their source order.</summary>
    [TestMethod]
    public void ASequencesOwningTableIsTheOneTheSearchPathFinds()
    {
        var model = Build("create table public.t (id int); create sequence public.sb owned by t.id; create sequence public.sa;");

        CollectionAssert.AreEqual(new[] { "public.sb", "public.sa" }, model.Sequences.Keys.ToArray());
        Assert.AreEqual("public.t", model.Sequences["public.sb"].ResolvedOwnedByTable);

        var onPath = Build("create schema s; create table public.t (id int); create sequence public.sb owned by t.id; create sequence public.sc owned by nosuch.id;", searchPath: ["s", "public"]);

        Assert.AreEqual("public.t", onPath.Sequences["public.sb"].ResolvedOwnedByTable);
        Assert.AreEqual("s.nosuch", onPath.Sequences["public.sc"].ResolvedOwnedByTable);
    }

    [TestMethod]
    public void UnorderedSetsAreSortedAndOrderedListsKeepTheirOrder()
    {
        var model = Build(
            "create table public.t (a int, b int) with (fillfactor = 70, autovacuum_enabled = false);"
            + " create publication p for table public.t (b, a);"
            + " create policy pol on public.t to \"Bob\", bob, alice using (a > 0);"
            + " create function public.tf() returns trigger language plpgsql as $$ begin return new; end $$;"
            + " create trigger tr before update or delete or insert or truncate on public.t for each statement execute function public.tf();");

        CollectionAssert.AreEqual(new[] { "autovacuum_enabled", "fillfactor" }, model.Tables["public.t"].NormalizedStorageOptions.Select(static option => option.Name).ToArray());
        CollectionAssert.AreEqual(new[] { "a", "b" }, model.Publications.Values.Single().Tables.Single().NormalizedColumns.ToArray());
        CollectionAssert.AreEqual(new[] { "alice", "Bob", "bob" }, model.Policies.Values.Single().NormalizedRoles.ToArray());
        // The events are kept in the order the parser gives them (PostgreSQL's), not sorted.
        CollectionAssert.AreEqual(new[] { "INSERT", "UPDATE", "DELETE", "TRUNCATE" }, model.Triggers.Values.Single().Events.ToArray());
    }

    [TestMethod]
    public void AggregateOptionsAndACollationsProviderAreInComparisonForm()
    {
        var model = Build("create aggregate public.ag(int) (sfunc = int4pl, stype = int, initcond = '0'); create collation public.c (provider = 'ICU', locale = 'und');");

        CollectionAssert.AreEqual(new[] { "[initcond, 0]", "[sfunc, int4pl]", "[stype, int4]" }, model.Aggregates.Values.Single().NormalizedOptions.Select(static option => option.ToString()).ToArray());
        Assert.AreEqual("icu", model.Collations.Values.Single().Provider);
    }

    /// <summary>The functions an aggregate refers to are a set, kept sorted, not in the order of its options.</summary>
    [TestMethod]
    public void AnAggregatesFunctionsAreSorted()
    {
        var model = Build(
            "create function public.zs(int, int) returns int language sql as 'select 1'; create function public.af(int) returns int language sql as 'select 1';"
            + " create aggregate public.ag(int) (sfunc = public.zs, stype = int, finalfunc = public.af);");

        CollectionAssert.AreEqual(new[] { "public.af", "public.zs" }, model.Aggregates.Values.Single().ReferencedFunctions.ToArray());
    }

    /// <summary>The objects a view resolves to are a set, kept sorted by key.</summary>
    [TestMethod]
    public void AViewsResolvedTablesAreSorted()
    {
        var model = Build("create table public.b (x int); create table public.a (y int); create view public.v as select x, y from public.b, public.a;");

        Assert.AreEqual("public.a|public.b", string.Join("|", model.Views["public.v"].ResolvedTables.Select(static table => table.Key)));
    }

    /// <summary>A configuration's <c>COPY</c> names a configuration and its mappings name dictionaries: each is the project's own object when the project declares one of that kind.</summary>
    [TestMethod]
    public void ATextSearchConfigurationNamesTheProjectsObjectsOfTheRightKind()
    {
        var model = Build(
            "create text search configuration public.c1 (parser = default); create text search dictionary public.d1 (template = simple);"
            + " create text search configuration public.c2 (copy = c1); create text search configuration public.c3 (copy = d1);"
            + " alter text search configuration public.c1 alter mapping for word with d1, c1, english_stem;");

        var c1 = model.TextSearchConfigurations["tsconfiguration:public.c1"];
        Assert.IsNull(c1.NormalizedCopyFrom);
        CollectionAssert.AreEqual(new[] { "public.d1", "c1", "english_stem" }, c1.NormalizedMappings["word"].ToArray());
        Assert.AreEqual("public.c1", model.TextSearchConfigurations["tsconfiguration:public.c2"].NormalizedCopyFrom);
        Assert.AreEqual("d1", model.TextSearchConfigurations["tsconfiguration:public.c3"].NormalizedCopyFrom);
    }

    /// <summary>
    /// A trigger's <c>WHEN</c> is canonicalized against the columns of its own table, the one in its schema: there <c>new.c::text</c> on a <c>varchar</c> column is
    /// the <c>new.c</c> PostgreSQL adds the cast to. A trigger on a table the project does not declare still has a comparison form.
    /// </summary>
    [TestMethod]
    public void ATriggersConditionIsReadAgainstItsOwnTable()
    {
        var model = Build(
            "create schema s; create table public.t (c int); create table s.t (c varchar(5));"
            + " create function public.tf() returns trigger language plpgsql as $$ begin return new; end $$;"
            + " create trigger t1 before update on s.t for each row when (new.c::text = 'x') execute function public.tf();"
            + " create trigger t2 before update on s.t for each row when (new.c = 'x') execute function public.tf();"
            + " create trigger t3 before update on public.nosuch for each row when (new.c = 'x') execute function public.tf();");

        var triggers = model.Triggers.Values.ToDictionary(static trigger => trigger.Name);
        Assert.AreEqual(triggers["t2"].NormalizedWhenCondition, triggers["t1"].NormalizedWhenCondition);
        Assert.IsNotNull(triggers["t3"].NormalizedWhenCondition);
    }

    /// <summary>A CHECK is canonicalized against its own table's columns, so the <c>::text</c> PostgreSQL adds to a <c>varchar</c> column folds there, and not for a same-named table elsewhere.</summary>
    [TestMethod]
    public void ACheckIsReadAgainstItsOwnTable()
    {
        var model = Build(
            "create schema s; create table public.t (c int, constraint p1 check (c::text = 'x'), constraint p2 check (c = 'x'));"
            + " create table s.t (c varchar(5), constraint s1 check (c::text = 'x'), constraint s2 check (c = 'x'));");

        Assert.AreEqual(Check(model, "s2"), Check(model, "s1"));
        Assert.AreNotEqual(Check(model, "p2"), Check(model, "p1"));
    }

    /// <summary>
    /// A column of a domain is canonicalized as the type the domain is over, found as PostgreSQL finds it: a qualified name in its schema, an unqualified one along
    /// the table's schema, then <c>public</c>, and a domain over a domain followed down.
    /// </summary>
    [TestMethod]
    public void AColumnOfADomainIsReadAsTheTypeTheDomainIsOver()
    {
        const string Checks = "constraint {0}1 check (c::text = 'x'), constraint {0}2 check (c = 'x')";
        var model = Build(
            "create schema s; create domain public.dv as varchar(5); create domain s.sv as varchar(5); create domain s.v1 as varchar(5); create domain s.v2 as v1;"
            + $" create table public.a (c dv, {string.Format(Checks, "a")}); create table public.b (c s.sv, {string.Format(Checks, "b")});"
            + $" create table s.c (c sv, {string.Format(Checks, "c")}); create table s.d (c dv, {string.Format(Checks, "d")});"
            + $" create table s.e (c v2, {string.Format(Checks, "e")});",
            searchPath: ["s", "public"]);

        foreach (var name in new[] { "a", "b", "c", "d", "e" })
        {
            Assert.AreEqual(Check(model, name + "2"), Check(model, name + "1"), name);
        }
    }

    /// <summary>An unqualified domain is the one in the table's schema or in <c>public</c>, not one of that name in another schema.</summary>
    [TestMethod]
    public void AnUnqualifiedDomainIsNotFoundInAnotherSchema()
    {
        var model = Build("create schema s; create domain s.dv as varchar(5); create domain public.dv as text; create table public.t (c dv, constraint k1 check (c::text = 'x'), constraint k2 check (c = 'x'));");

        Assert.AreNotEqual(Check(model, "k2"), Check(model, "k1"));
    }

    /// <summary>A cycle of domains (which PostgreSQL refuses) does not hang the pass.</summary>
    [TestMethod]
    [Timeout(20000, CooperativeCancellation = true)]
    public void ACycleOfDomainsIsFollowedOnlySoFar()
    {
        var model = Build("create domain public.d1 as d2 check (VALUE is not null); create domain public.d2 as d1; create table public.t (c d1, constraint k check (c::text = 'x'));");

        Assert.IsNotNull(Check(model, "k"));
        Assert.IsNotNull(model.Types["public.d1"].DomainCheckConstraints.Single().NormalizedExpression);
    }

    /// <summary>
    /// PostgreSQL stores the CHECK of a domain over a domain with <c>VALUE</c> cast to the root type (G-184), so that cast is left out, wherever it is in the tree; a cast
    /// the author wrote with a modifier or as an array, or to another type, is kept.
    /// </summary>
    [TestMethod]
    public void ADomainOverADomainLeavesOutTheCastOfValueToTheRootType()
    {
        var model = Build(
            "create domain public.a as text; create domain public.d1 as int4; create domain public.n1 as numeric;"
            + " create domain public.x1 as d1 check (VALUE > 0 AND VALUE < 10); create domain public.x2 as d1 check (VALUE::int4 > 0 AND VALUE::int4 < 10);"
            + " create domain public.y1 as d1 check (abs(VALUE) > 0); create domain public.y2 as d1 check (abs(VALUE::integer) > 0);"
            + " create domain public.z1 as n1 check (VALUE > 0); create domain public.z2 as n1 check (VALUE::numeric(10,2) > 0);"
            + " create domain public.w1 as d1 check (VALUE is not null); create domain public.w2 as d1 check (VALUE::int4[] is not null);");

        Assert.AreEqual(DomainCheck(model, "x1"), DomainCheck(model, "x2"));
        Assert.AreEqual(DomainCheck(model, "y1"), DomainCheck(model, "y2"));
        Assert.AreNotEqual(DomainCheck(model, "z1"), DomainCheck(model, "z2"));
        Assert.AreNotEqual(DomainCheck(model, "w1"), DomainCheck(model, "w2"));
    }

    /// <summary>An unqualified base of a domain in another schema is looked for in that domain's schema, down the chain.</summary>
    [TestMethod]
    public void ADomainChainIsFollowedInEachDomainsSchema()
    {
        var model = Build(
            "create schema s; create domain s.d1 as int4; create domain s.d2 as d1;"
            + " create domain s.x1 as d2 check (VALUE > 0); create domain s.x2 as d2 check (VALUE::int4 > 0);"
            + " create domain s.y1 as d1 check (VALUE > 0); create domain s.y2 as d1 check (VALUE::int4 > 0);",
            searchPath: ["s", "public"]);

        Assert.AreEqual(DomainCheck(model, "x1", "s"), DomainCheck(model, "x2", "s"));
        Assert.AreEqual(DomainCheck(model, "y1", "s"), DomainCheck(model, "y2", "s"));
    }

    /// <summary>A key's <c>COLLATE</c> that is the column's own is left out (G-155); another is kept; a key on a column the table lacks is read without failing.</summary>
    [TestMethod]
    public void AKeysCollationIsLeftOutOnlyWhenItIsTheColumnsOwn()
    {
        var model = Build("create table public.t (c text, d text collate \"C\"); create index i1 on public.t (c collate \"C\", d collate \"C\"); create index i2 on public.t (nosuch collate \"C\");");

        CollectionAssert.AreEqual(new[] { "C", null }, model.Indexes["public.i1"].KeyElements.Select(static key => key.CollationName).ToArray());
        Assert.AreEqual("C", model.Indexes["public.i2"].KeyElements.Single().CollationName);
    }

    /// <summary>PostgreSQL links a commutator both ways, so the partner of an operator that names one gets it back, found by its schema or along the search path.</summary>
    [TestMethod]
    public void AnOperatorsCommutatorLinksBack()
    {
        const string Function = "create schema s; create function s.f(int, int) returns bool language sql as 'select true';";
        var qualified = Build(Function + " create operator s.<# (function = s.f, leftarg = int, rightarg = int, commutator = operator(s.#>)); create operator s.#> (function = s.f, leftarg = int, rightarg = int);");
        var onPath = Build(Function + " create operator s.<# (function = s.f, leftarg = int, rightarg = int, commutator = #>); create operator s.#> (function = s.f, leftarg = int, rightarg = int);", searchPath: ["s", "public"]);

        Assert.AreEqual("s.<#", qualified.Operators["s.#>(int4,int4)"].Commutator);
        Assert.AreEqual("s.<#", onPath.Operators["s.#>(int4,int4)"].Commutator);
    }

    /// <summary>A rule's comparison form; text PostgreSQL's lexer cannot read keeps its case, with its white space collapsed.</summary>
    [TestMethod]
    public void ARulesTextIsFoldedOrElseOnlyItsWhiteSpaceIsCollapsed()
    {
        Assert.IsNull(SemanticDiffNormalizationPass.NormalizeRuleText(null));
        Assert.IsNull(SemanticDiffNormalizationPass.NormalizeRuleText("  "));
        Assert.AreEqual("create rule r as on insert to t do instead nothing", SemanticDiffNormalizationPass.NormalizeRuleText("CREATE OR REPLACE RULE r AS ON INSERT TO t DO INSTEAD NOTHING;"));
        Assert.AreEqual("CREATE RULE r AS 'x", SemanticDiffNormalizationPass.NormalizeRuleText("CREATE OR REPLACE RULE r  AS 'x ;"));
    }

    private static string? Check(DatabaseModel model, string name)
        => model.Constraints.Values.Single(constraint => constraint.Name == name).NormalizedCheckExpression;

    private static string? DomainCheck(DatabaseModel model, string domain, string schema = "public")
        => model.Types[$"{schema}.{domain}"].DomainCheckConstraints.Single().NormalizedExpression;

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? searchPath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath);
}

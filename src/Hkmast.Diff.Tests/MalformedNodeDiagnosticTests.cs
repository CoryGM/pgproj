using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: the diff engine's guards. A null model is refused by name, and an object without a key or a name (which only a defect elsewhere can make) is reported as an
/// error diagnostic of <see cref="DiffResult.Diagnostics"/> naming the step that met it, on either side and for every kind, without stopping the comparison.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class MalformedNodeDiagnosticTests
{
    private const string Table = "CREATE TABLE public.t (a integer, CONSTRAINT t_a_check CHECK (a > 0)); CREATE INDEX t_a_idx ON public.t (a);";

    [TestMethod]
    public void ANullModelIsRefusedByName()
    {
        var model = Build(Table);

        Assert.AreEqual("oldModel", Assert.ThrowsExactly<ArgumentNullException>(() => new DiffEngine().Execute(null!, model)).ParamName);
        Assert.AreEqual("newModel", Assert.ThrowsExactly<ArgumentNullException>(() => new DiffEngine().Execute(model, null!)).ParamName);
    }

    [TestMethod]
    public void ATableWithoutANameIsReportedOnEitherSide()
    {
        AssertReported(Execute(WithTable(Build(Table), UnnamedTable), Build(Table)), "DiffTables", "missing a name");
        AssertReported(Execute(Build(Table), WithTable(Build(Table), UnnamedTable)), "DiffTables", "missing a name");
        AssertReported(Execute(Build(""), WithTable(Build(Table), UnnamedTable)), "DiffTables", "missing a name");
    }

    [TestMethod]
    public void ARemovedTablesColumnsAreRemovedWithIt()
    {
        var result = Execute(Build(Table), Build(""));

        Assert.AreEqual("public.t", result.RemovedTables.Single().Key);
        Assert.AreEqual("a", result.RemovedColumns.Single().Name);
    }

    [TestMethod]
    public void ABlankOrMissingConstraintKeyIsReportedForEveryTable()
    {
        static DatabaseModel BlankKey(DatabaseModel model) => WithTable(model, static table => table with { ConstraintKeys = [.. table.ConstraintKeys, " "] });
        static DatabaseModel MissingKey(DatabaseModel model) => WithTable(model, static table => table with { ConstraintKeys = [.. table.ConstraintKeys, "public.t.gone"] });

        AssertReported(Execute(BlankKey(Build(Table)), Build("")), "DiffTables(old)", "blank constraint key");
        AssertReported(Execute(Build(""), MissingKey(Build(Table))), "DiffTables(new)", "was not found");
        AssertReported(Execute(BlankKey(Build(Table)), Build(Table)), "DiffConstraints(old)", "blank constraint key");
        AssertReported(Execute(Build(Table), MissingKey(Build(Table))), "DiffConstraints(new)", "was not found");
    }

    [TestMethod]
    public void AColumnWithoutANameIsReportedOnEitherSide()
    {
        static DatabaseModel UnnamedColumn(DatabaseModel model) => WithColumn(model, static column => column with { Name = "" });

        AssertReported(Execute(UnnamedColumn(Build(Table)), Build(Table)), "DiffColumns", "missing a name");
        AssertReported(Execute(Build(Table), UnnamedColumn(Build(Table))), "DiffColumns", "missing a name");
        AssertReported(Execute(Build("CREATE TABLE public.t (b integer);"), UnnamedColumn(Build(Table))), "DiffColumns", "missing a name");
    }

    [TestMethod]
    public void ARenamedColumnWithoutAKeyIsReportedOnEitherSide()
    {
        // The old column is found by its name, so it can lack a key and still be paired.
        var live = Build("CREATE TABLE public.t (a integer);");
        var project = WithColumn(Build("CREATE TABLE public.t (b integer);"), static column => column with { RenamedFrom = "a" });

        AssertReported(Execute(WithColumn(live, static column => column with { Key = "" }), project), "DiffColumns", "missing a key");
        AssertReported(Execute(live, WithColumn(project, static column => column with { Key = "" })), "DiffColumns", "missing a key");
    }

    [TestMethod]
    public void AConstraintOrIndexWithoutANameIsReportedOnEitherSide()
    {
        var withoutCheck = Build("CREATE TABLE public.t (a integer, CONSTRAINT t_a_check CHECK (a > 0));");

        AssertReported(Execute(UnnamedConstraint(Build(Table), "public.t.t_a_check"), Build(Table)), "DiffConstraints", "missing a name");
        AssertReported(Execute(Build(Table), UnnamedConstraint(Build(Table), "public.t.t_a_check")), "DiffConstraints", "missing a name");
        AssertReported(Execute(Build("CREATE TABLE public.t (a integer);"), UnnamedConstraint(Build(Table), "public.t.t_a_check")), "DiffConstraints", "missing a name");
        AssertReported(Execute(UnnamedIndex(Build(Table)), Build(Table)), "DiffIndexes", "missing a name");
        AssertReported(Execute(Build(Table), UnnamedIndex(Build(Table))), "DiffIndexes", "missing a name");
        AssertReported(Execute(withoutCheck, UnnamedIndex(Build(Table))), "DiffIndexes", "missing a name");
    }

    [TestMethod]
    [DataRow("DiffFunctions", "CREATE FUNCTION public.f() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;")]
    [DataRow("DiffProcedures", "CREATE PROCEDURE public.p() LANGUAGE sql AS $$ SELECT 1 $$;")]
    [DataRow("DiffTriggers", "CREATE TABLE public.t (a integer); CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; CREATE TRIGGER tr BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf();")]
    [DataRow("DiffPolicies", "CREATE TABLE public.t (a integer); CREATE POLICY pol ON public.t USING (a > 0);")]
    [DataRow("DiffEventTriggers", "CREATE FUNCTION public.ef() RETURNS event_trigger LANGUAGE plpgsql AS $$ BEGIN END $$; CREATE EVENT TRIGGER et ON ddl_command_start EXECUTE FUNCTION public.ef();")]
    [DataRow("DiffOperators", "CREATE FUNCTION public.eq(integer, integer) RETURNS boolean LANGUAGE sql AS $$ SELECT $1 = $2 $$; CREATE OPERATOR public.=== (LEFTARG = integer, RIGHTARG = integer, FUNCTION = public.eq);")]
    [DataRow("DiffRules", "CREATE TABLE public.t (a integer); CREATE RULE r AS ON INSERT TO public.t DO INSTEAD NOTHING;")]
    [DataRow("DiffAggregates", "CREATE AGGREGATE public.total(integer) (SFUNC = int4pl, STYPE = integer);")]
    [DataRow("DiffCollations", "CREATE COLLATION public.c1 (provider = icu, locale = 'und');")]
    [DataRow("DiffStatistics", "CREATE TABLE public.t (a integer, b integer); CREATE STATISTICS public.st ON a, b FROM public.t;")]
    [DataRow("DiffTextSearchDictionaries", "CREATE TEXT SEARCH DICTIONARY public.d (TEMPLATE = simple);")]
    [DataRow("DiffTextSearchConfigurations", "CREATE TEXT SEARCH CONFIGURATION public.cfg (COPY = pg_catalog.simple);")]
    [DataRow("DiffPublications", "CREATE PUBLICATION pub FOR ALL TABLES;")]
    [DataRow("DiffOwners", "CREATE TABLE public.t (a integer); ALTER TABLE public.t OWNER TO someone;")]
    [DataRow("DiffSchemaDefinitions", "CREATE SCHEMA app; COMMENT ON SCHEMA app IS 'x';")]
    [DataRow("DiffCasts", "CREATE TYPE public.mood AS ENUM ('a'); CREATE FUNCTION public.to_mood(integer) RETURNS public.mood LANGUAGE sql AS $$ SELECT 'a'::public.mood $$; CREATE CAST (integer AS public.mood) WITH FUNCTION public.to_mood(integer);")]
    [DataRow("DiffViews", "CREATE VIEW public.v AS SELECT 1 AS a;")]
    [DataRow("DiffTypes", "CREATE TYPE public.mood AS ENUM ('a');")]
    [DataRow("DiffSequences", "CREATE SEQUENCE public.s;")]
    [DataRow("DiffForeignDataWrappers", "CREATE FOREIGN DATA WRAPPER w;")]
    [DataRow("DiffForeignServers", "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER srv FOREIGN DATA WRAPPER w;")]
    [DataRow("DiffUserMappings", "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER srv FOREIGN DATA WRAPPER w; CREATE USER MAPPING FOR someone SERVER srv;")]
    public void AnObjectWithoutANameIsReportedForEveryKind(string source, string sql)
    {
        var model = Build(sql);
        var unnamed = Unnamed(model, source);

        AssertReported(Execute(Build(""), unnamed), source, "missing a name");
        AssertReported(Execute(model, unnamed), source, "missing a name");
        AssertReported(Execute(unnamed, model), source, "missing a name");
    }

    [TestMethod]
    public void AGrantWithoutANameDoesNotStopTheDiff()
    {
        // Diff reports changes, not diagnostics; what it must not do is fail on the object.
        var model = Build("CREATE TABLE public.t (a integer); GRANT SELECT ON public.t TO someone;");
        var unnamed = model with { Grants = model.Grants.ToDictionary(static pair => pair.Key, static pair => pair.Value with { Name = "" }) };

        Assert.AreEqual(0, new DiffEngine().Diff(unnamed, model).Added.Count);
        Assert.AreEqual(0, new DiffEngine().Diff(model, unnamed).Removed.Count);
    }

    private static readonly Func<TableDefinition, TableDefinition> UnnamedTable = static table => table with { Name = "" };

    private static DatabaseModel WithTable(DatabaseModel model, Func<TableDefinition, TableDefinition> change)
        => model with { Tables = model.Tables.ToDictionary(static pair => pair.Key, pair => change(pair.Value), SqlIdentifiers.NameComparer) };

    private static DatabaseModel WithColumn(DatabaseModel model, Func<ColumnDefinition, ColumnDefinition> change)
        => WithTable(model, table => table with { Columns = [.. table.Columns.Select(change)] });

    private static DatabaseModel UnnamedConstraint(DatabaseModel model, string constraintKey)
        => model with
        {
            Constraints = model.Constraints.ToDictionary(
                static pair => pair.Key,
                pair => SqlIdentifiers.NameComparer.Equals(pair.Key, constraintKey) ? pair.Value with { Name = "" } : pair.Value,
                SqlIdentifiers.NameComparer),
        };

    private static DatabaseModel UnnamedIndex(DatabaseModel model)
        => model with { Indexes = model.Indexes.ToDictionary(static pair => pair.Key, static pair => pair.Value with { Name = "" }, SqlIdentifiers.NameComparer) };

    private static DatabaseModel Unnamed(DatabaseModel model, string source)
        => source switch
        {
            "DiffFunctions" => model with { Functions = Blank(model.Functions, static node => node with { Name = "" }) },
            "DiffProcedures" => model with { Procedures = Blank(model.Procedures, static node => node with { Name = "" }) },
            "DiffTriggers" => model with { Triggers = Blank(model.Triggers, static node => node with { Name = "" }) },
            "DiffPolicies" => model with { Policies = Blank(model.Policies, static node => node with { Name = "" }) },
            "DiffEventTriggers" => model with { EventTriggers = Blank(model.EventTriggers, static node => node with { Name = "" }) },
            "DiffOperators" => model with { Operators = Blank(model.Operators, static node => node with { Name = "" }) },
            "DiffRules" => model with { Rules = Blank(model.Rules, static node => node with { Name = "" }) },
            "DiffAggregates" => model with { Aggregates = Blank(model.Aggregates, static node => node with { Name = "" }) },
            "DiffCollations" => model with { Collations = Blank(model.Collations, static node => node with { Name = "" }) },
            "DiffStatistics" => model with { Statistics = Blank(model.Statistics, static node => node with { Name = "" }) },
            "DiffTextSearchDictionaries" => model with { TextSearchDictionaries = Blank(model.TextSearchDictionaries, static node => node with { Name = "" }) },
            "DiffTextSearchConfigurations" => model with { TextSearchConfigurations = Blank(model.TextSearchConfigurations, static node => node with { Name = "" }) },
            "DiffPublications" => model with { Publications = Blank(model.Publications, static node => node with { Name = "" }) },
            "DiffOwners" => model with { Owners = Blank(model.Owners, static node => node with { Name = "" }) },
            "DiffSchemaDefinitions" => model with { SchemaDefinitions = Blank(model.SchemaDefinitions, static node => node with { Name = "" }) },
            "DiffCasts" => model with { Casts = Blank(model.Casts, static node => node with { Name = "" }) },
            "DiffViews" => model with { Views = Blank(model.Views, static node => node with { Name = "" }) },
            "DiffTypes" => model with { Types = Blank(model.Types, static node => node with { Name = "" }) },
            "DiffSequences" => model with { Sequences = Blank(model.Sequences, static node => node with { Name = "" }) },
            "DiffForeignDataWrappers" => model with { ForeignDataWrappers = Blank(model.ForeignDataWrappers, static node => node with { Name = "" }) },
            "DiffForeignServers" => model with { ForeignServers = Blank(model.ForeignServers, static node => node with { Name = "" }) },
            "DiffUserMappings" => model with { UserMappings = Blank(model.UserMappings, static node => node with { Name = "" }) },
            _ => throw new ArgumentOutOfRangeException(nameof(source), source, null),
        };

    private static Dictionary<string, T> Blank<T>(IReadOnlyDictionary<string, T> nodes, Func<T, T> change)
    {
        Assert.AreNotEqual(0, nodes.Count, "The statement made no object of the kind.");
        return nodes.ToDictionary(static pair => pair.Key, pair => change(pair.Value), SqlIdentifiers.NameComparer);
    }

    private static DiffResult Execute(DatabaseModel oldModel, DatabaseModel newModel) => new DiffEngine().Execute(oldModel, newModel);

    private static void AssertReported(DiffResult result, string source, string message)
        => Assert.IsTrue(
            result.Diagnostics.Any(diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Source == source && diagnostic.Message.Contains(message, StringComparison.Ordinal)),
            $"No error from {source} saying '{message}': " + string.Join("; ", result.Diagnostics.Select(static diagnostic => $"{diagnostic.Source}: {diagnostic.Message}")));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

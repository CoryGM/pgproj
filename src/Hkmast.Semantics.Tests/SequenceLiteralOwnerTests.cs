// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-386: every kind of object whose expressions PostgreSQL resolves when it is created has a missing sequence it names reported, in the order its texts are
/// written; a <c>nextval</c> name must be a sequence; an extension makes a missing relation, not a missing sequence, lenient; and each report is placed at its object.
/// </summary>
[TestClass]
public sealed class SequenceLiteralOwnerTests
{
    private const string Sequence = "nextval('nosuch')";

    [TestMethod]
    [DataRow("CREATE TABLE public.t (a bigint); CREATE INDEX t_i ON public.t ((a + " + Sequence + "));", "Index 'public.t_i'")]
    [DataRow("CREATE DOMAIN public.d AS bigint CHECK (VALUE < " + Sequence + ");", "Type 'public.d'")]
    [DataRow("CREATE TABLE public.t (a bigint); CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$; "
        + "CREATE TRIGGER t_tr BEFORE INSERT ON public.t FOR EACH ROW WHEN (NEW.a < " + Sequence + ") EXECUTE FUNCTION public.tf();", "Trigger ")]
    [DataRow("CREATE TABLE public.t (a bigint); CREATE TABLE public.u (a bigint); CREATE RULE r AS ON INSERT TO public.t DO ALSO INSERT INTO public.u VALUES (" + Sequence + ");", "Rule ")]
    [DataRow("CREATE TABLE public.t (a bigint, b bigint); CREATE STATISTICS public.st ON (a + " + Sequence + "), b FROM public.t;", "Statistics 'statistics:public.st'")]
    [DataRow("CREATE PROCEDURE public.p() LANGUAGE sql AS $$SELECT " + Sequence + "$$;", "Procedure ")]
    public void AMissingSequenceAnyObjectNamesIsReported(string sql, string owner)
    {
        var diagnostic = Missing(Build(sql), "nosuch").Single();

        StringAssert.StartsWith(diagnostic.Message, owner);
    }

    [TestMethod]
    public void APartitionKeysLiteralIsRead()
    {
        var diagnostic = Missing(Build("CREATE TABLE public.p (a oid) PARTITION BY LIST ((a = 'nosuch'::regclass::oid));"), "nosuch").Single();

        StringAssert.StartsWith(diagnostic.Message, "Table 'public.p' references missing relation");
    }

    [TestMethod]
    public void AnIndexsKeyIsReadBeforeItsPredicate()
    {
        var model = Build("CREATE TABLE public.t (a bigint); CREATE INDEX t_i ON public.t ((a + nextval('first'))) WHERE a < nextval('second');");

        CollectionAssert.AreEqual(new[] { "first", "second" }, Names(model));
    }

    [TestMethod]
    public void ADomainsChecksAreReadBeforeItsDefault()
    {
        var model = Build("CREATE DOMAIN public.d AS bigint DEFAULT nextval('second') CHECK (VALUE < nextval('first'));");

        CollectionAssert.AreEqual(new[] { "first", "second" }, Names(model));
    }

    [TestMethod]
    public void AParametersDefaultIsReadWhateverTheRoutinesLanguage()
    {
        var model = Build("CREATE FUNCTION public.f(a bigint DEFAULT nextval('nosuch')) RETURNS bigint LANGUAGE plpgsql AS $$BEGIN RETURN a; END$$;");

        Assert.HasCount(1, Missing(model, "nosuch"));
    }

    [TestMethod]
    public void ANextvalNameMustBeASequence()
    {
        var model = Build("CREATE TABLE public.t (a bigint); CREATE TABLE public.u (a bigint DEFAULT nextval('t'));");

        StringAssert.Contains(Missing(model, "t").Single().Message, "missing sequence 't'");
    }

    [TestMethod]
    [DataRow("pg_nosuch")]
    [DataRow("pg_toast")]
    public void AnUnqualifiedSequenceNamedLikeACatalogIsStillLookedFor(string name)
        => Assert.HasCount(1, Missing(Build($"CREATE TABLE public.u (a bigint DEFAULT nextval('{name}'));"), name));

    [TestMethod]
    [DataRow("pg_toast.s")]
    [DataRow("pg_temp.s")]
    [DataRow("pg_toast_temp.s")]
    [DataRow("information_schema.s")]
    public void ASequenceInASystemSchemaIsNotLookedFor(string name)
        => Assert.IsEmpty(Missing(Build($"CREATE TABLE public.u (a bigint DEFAULT nextval('{name}'));"), name));

    [TestMethod]
    public void AnExtensionMakesAMissingRelationLenientButNotAMissingSequence()
    {
        var model = Build(
            "CREATE EXTENSION citext; CREATE TABLE public.u (a bigint DEFAULT nextval('noseq'), b oid DEFAULT 'norel'::regclass::oid);",
            schemas: ["public"]);

        Assert.AreEqual(SemanticDiagnosticSeverity.Error, Missing(model, "noseq").Single().Severity);
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, Missing(model, "norel").Single().Severity);
    }

    [TestMethod]
    public void AMissingRelationIsAnErrorWithoutAnExtension()
    {
        var model = Build("CREATE TABLE public.u (b oid DEFAULT 'norel'::regclass::oid);", schemas: ["public"]);

        Assert.AreEqual(SemanticDiagnosticSeverity.Error, Missing(model, "norel").Single().Severity);
    }

    [TestMethod]
    public void AReportIsPlacedAtItsObject()
    {
        var model = Build("CREATE TABLE public.t (a bigint);\n\nCREATE VIEW public.v AS SELECT nextval('nosuch') AS n;", filePath: "schema.sql");

        var location = Missing(model, "nosuch").Single().Location;
        Assert.IsNotNull(location);
        Assert.AreEqual(3, location.Line);
    }

    [TestMethod]
    public void AColumnsReportIsPlacedAtTheColumn()
    {
        var model = Build("CREATE TABLE public.s (a bigint);\n\nCREATE TABLE public.t (\n  a bigint DEFAULT nextval('nosuch')\n);", filePath: "schema.sql");

        var location = Missing(model, "nosuch").Single().Location;
        Assert.IsNotNull(location);
        Assert.AreEqual(4, location.Line);
    }

    [TestMethod]
    public void ASystemTableIsNoMissingRelation()
    {
        var model = Build("CREATE VIEW public.v AS SELECT table_name FROM information_schema.tables; CREATE VIEW public.w AS SELECT information_schema.tables.table_name FROM information_schema.tables;", schemas: ["public"]);

        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error), string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
    }

    private static SemanticDiagnostic[] Missing(DatabaseModel model, string name)
        => model.Diagnostics.Where(d => d.Source == "SequenceLiteralCheck" && d.Message.EndsWith($" '{name}'.", StringComparison.Ordinal)).ToArray();

    private static string[] Names(DatabaseModel model)
        => model.Diagnostics.Where(static d => d.Source == "SequenceLiteralCheck").Select(static d => d.Message.Split('\'')[^2]).ToArray();

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? schemas = null, string? filePath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = filePath }], schemas);
}

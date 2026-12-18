using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: what a type's comparison reports: its kind, its fields' comments, the form of an enum or composite with no structure (only when nothing else differs),
/// a domain's array dimensions and interval fields, checks the database has not validated, and checks compared as PostgreSQL rendered them (only when it
/// rendered every check of both sides, aligned where they differ only in how they nest).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class TypeComparisonDetailDiffTests
{
    [TestMethod]
    public void AChangedKindIsReportedWithTheStructure()
    {
        var details = Details("CREATE DOMAIN public.ty AS int;", "CREATE TYPE public.ty AS ENUM ('x');");

        Assert.IsTrue(details.Any(static detail => detail.PropertyName == nameof(TypeDefinition.TypeKind)), Describe(details));
        Assert.IsFalse(details.Any(static detail => detail.PropertyName == "Form"), "the form is reported only when nothing else differs");
    }

    [TestMethod]
    public void ACompositeFieldsCommentIsReported()
    {
        var detail = Details(
            "CREATE TYPE public.ty AS (x int); COMMENT ON COLUMN public.ty.x IS 'a';",
            "CREATE TYPE public.ty AS (x int); COMMENT ON COLUMN public.ty.x IS 'b';").Single();

        Assert.AreEqual(nameof(TypeDefinition.ColumnComments), detail.PropertyName);
        Assert.AreEqual("x: 'a'", detail.OldValue);
        Assert.AreEqual("x: 'b'", detail.NewValue);
    }

    [TestMethod]
    [DataRow("CREATE TYPE public.ty AS ENUM ();", "CREATE TYPE public.ty AS ();", "enum", "composite")]
    [DataRow("CREATE TYPE public.ty AS ();", "CREATE TYPE public.ty AS ENUM ();", "composite", "enum")]
    public void TheFormOfATypeWithNoStructureIsReported(string oldSql, string newSql, string oldForm, string newForm)
    {
        var detail = Details(oldSql, newSql).Single(static detail => detail.PropertyName == "Form");

        Assert.AreEqual(oldForm, detail.OldValue);
        Assert.AreEqual(newForm, detail.NewValue);
    }

    [TestMethod]
    public void ATypeThatIsNeitherEnumNorCompositeHasNoForm()
    {
        const string Type = "CREATE TYPE public.ty AS ();";
        var oldModel = Build(Type);
        oldModel.Types = oldModel.Types.ToDictionary(static pair => pair.Key, static pair => pair.Value with { IsComposite = false }, SqlIdentifiers.NameComparer);

        var detail = new DiffEngine().Diff(oldModel, Build(Type)).Modified.Single().Details.Single();

        Assert.AreEqual("Form", detail.PropertyName);
        Assert.IsNull(detail.OldValue);
        Assert.AreEqual("composite", detail.NewValue);
    }

    [TestMethod]
    public void AFieldWithoutACanonicalTypeIsComparedOnItsDataType()
    {
        const string Type = "CREATE TYPE public.ty AS (x int);";
        var oldModel = WithField(Build(Type), static field => field with { ComparableType = null, DataType = "int4", RawType = "int" });
        var newModel = WithField(Build(Type), static field => field with { ComparableType = null, DataType = "int4", RawType = "integer" });

        Assert.IsEmpty(new DiffEngine().Diff(oldModel, newModel).Modified);
    }

    [TestMethod]
    public void AFieldWithOnlyItsTextIsComparedOnIt()
    {
        const string Type = "CREATE TYPE public.ty AS (x int);";
        var oldModel = WithField(Build(Type), static field => field with { ComparableType = null, DataType = null, RawType = null });
        var newModel = WithField(Build(Type), static field => field with { ComparableType = null, DataType = null, RawType = "int" });

        var detail = new DiffEngine().Diff(oldModel, newModel).Modified.Single().Details.Single();

        Assert.AreEqual(nameof(TypeDefinition.CompositeFields), detail.PropertyName);
        Assert.AreEqual("x:", detail.OldValue);
        Assert.AreEqual("x:int", detail.NewValue);
    }

    [TestMethod]
    public void ADomainsArrayDimensionsAreReported()
    {
        var detail = Details("CREATE DOMAIN public.d AS int[];", "CREATE DOMAIN public.d AS int[][];").Single();

        Assert.AreEqual(nameof(TypeDefinition.DomainBaseTypeArrayDimensions), detail.PropertyName);
        Assert.AreEqual("1", detail.OldValue);
        Assert.AreEqual("2", detail.NewValue);
    }

    [TestMethod]
    public void ADomainsIntervalFieldsAreReported()
    {
        var detail = Details("CREATE DOMAIN public.d AS interval YEAR;", "CREATE DOMAIN public.d AS interval MONTH;").Single();

        Assert.AreEqual(nameof(TypeDefinition.DomainIntervalFields), detail.PropertyName);
        Assert.AreEqual("year", detail.OldValue);
        Assert.AreEqual("month", detail.NewValue);
    }

    [TestMethod]
    public void ChecksTheDatabaseHasNotValidatedAreReportedInNameOrder()
    {
        var detail = Details(
            "CREATE DOMAIN public.d AS int; ALTER DOMAIN public.d ADD CONSTRAINT c2 CHECK (VALUE < 9) NOT VALID; ALTER DOMAIN public.d ADD CONSTRAINT c1 CHECK (VALUE > 0) NOT VALID;",
            "CREATE DOMAIN public.d AS int CONSTRAINT c1 CHECK (VALUE > 0) CONSTRAINT c2 CHECK (VALUE < 9);").Single();

        Assert.AreEqual("DomainCheckConstraintsValidated", detail.PropertyName);
        Assert.StartsWith("c1:", detail.OldValue!);
        StringAssert.Contains(detail.OldValue, ", c2:");
        Assert.EndsWith(" (NOT VALID)", detail.OldValue!);
        Assert.AreEqual(detail.OldValue![..^" (NOT VALID)".Length] + " (validated)", detail.NewValue);
    }

    [TestMethod]
    public void RenderedChecksThatDifferOnlyInHowTheyNestAreNoChange()
    {
        const string Domain = "CREATE DOMAIN public.d AS int CHECK (VALUE > 0 AND VALUE >= 1 AND VALUE <= 8 AND VALUE < 9);";
        var oldModel = Rendered(Build(Domain), "((VALUE > 0) AND (VALUE >= 1) AND (VALUE <= 8) AND (VALUE < 9))");
        var newModel = Rendered(Build(Domain), "((VALUE > 0) AND ((VALUE >= 1) AND (VALUE <= 8)) AND (VALUE < 9))");

        Assert.IsEmpty(new DiffEngine().Diff(oldModel, newModel).Modified);
    }

    [TestMethod]
    public void RenderedChecksAreShownAsRendered()
    {
        const string Domain = "CREATE DOMAIN public.d AS int CHECK (VALUE > 0);";
        var detail = new DiffEngine().Diff(Rendered(Build(Domain), "(VALUE > 0)"), Rendered(Build(Domain), "(VALUE > 1)")).Modified.Single().Details.Single();

        Assert.AreEqual(nameof(TypeDefinition.DomainCheckConstraints), detail.PropertyName);
        Assert.AreEqual(":(VALUE > 0)", detail.OldValue);
        Assert.AreEqual(":(VALUE > 1)", detail.NewValue);
    }

    [TestMethod]
    public void ChecksAreComparedAsWrittenWhenOneSideHasNone()
    {
        // Rendered on one side only, so neither side's renderings are used: the new check is shown as written.
        var detail = new DiffEngine().Diff(
            Build("CREATE DOMAIN public.d AS int;"),
            Rendered(Build("CREATE DOMAIN public.d AS int CHECK (VALUE > 0);"), "RENDERED")).Modified.Single().Details.Single();

        Assert.AreEqual(nameof(TypeDefinition.DomainCheckConstraints), detail.PropertyName);
        Assert.DoesNotContain("RENDERED", detail.NewValue!);
    }

    [TestMethod]
    public void ACheckWithoutARenderingKeepsAllChecksAsWritten()
    {
        // Two checks, only the first rendered on each side: the second, which differs as written, is still a change.
        var oldModel = RenderFirst(Build("CREATE DOMAIN public.d AS int CONSTRAINT a CHECK (VALUE > 0) CONSTRAINT b CHECK (VALUE < 9);"), "(VALUE > 0)");
        var newModel = RenderFirst(Build("CREATE DOMAIN public.d AS int CONSTRAINT a CHECK (VALUE > 0) CONSTRAINT b CHECK (VALUE < 8);"), "(VALUE > 0)");

        var detail = new DiffEngine().Diff(oldModel, newModel).Modified.Single().Details.Single();

        Assert.AreEqual(nameof(TypeDefinition.DomainCheckConstraints), detail.PropertyName);
    }

    private static DatabaseModel Rendered(DatabaseModel model, string rendering)
    {
        model.Types = model.Types.ToDictionary(
            static pair => pair.Key,
            pair => pair.Value with { DomainCheckConstraints = pair.Value.DomainCheckConstraints.Select(check => check with { ServerRenderedCheck = rendering }).ToArray() },
            SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel WithField(DatabaseModel model, Func<CompositeTypeFieldDefinition, CompositeTypeFieldDefinition> change)
    {
        model.Types = model.Types.ToDictionary(
            static pair => pair.Key,
            pair => pair.Value with { CompositeFields = pair.Value.CompositeFields.Select(change).ToArray() },
            SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel RenderFirst(DatabaseModel model, string rendering)
    {
        model.Types = model.Types.ToDictionary(
            static pair => pair.Key,
            pair => pair.Value with { DomainCheckConstraints = pair.Value.DomainCheckConstraints.Select((check, index) => index == 0 ? check with { ServerRenderedCheck = rendering } : check).ToArray() },
            SqlIdentifiers.NameComparer);
        return model;
    }

    private static IReadOnlyList<ModificationDetail> Details(string oldSql, string newSql)
        => new DiffEngine().Diff(Build(oldSql), Build(newSql)).Modified.Single().Details;

    private static string Describe(IEnumerable<ModificationDetail> details)
        => string.Join("; ", details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}"));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

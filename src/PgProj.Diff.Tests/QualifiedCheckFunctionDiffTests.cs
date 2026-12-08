using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-443: the database gives a <c>CHECK</c> back without the schema of a function or type on the search path (<c>is_ok(a)</c> for <c>public.is_ok(a)</c>), so
/// the lists of what the constraint uses may not tell the two apart; another schema's function of the name is still a change.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class QualifiedCheckFunctionDiffTests
{
    private const string Prelude = """
        CREATE SCHEMA app;
        CREATE FUNCTION public.is_ok(p integer) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT p > 0 $$;
        CREATE FUNCTION public.other(p integer) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT p > 0 $$;
        CREATE FUNCTION app.is_ok(p integer) RETURNS boolean LANGUAGE sql IMMUTABLE AS $$ SELECT p > 1 $$;
        CREATE DOMAIN public.small AS integer;

        """;

    [TestMethod]
    [DataRow("public", "is_ok(a)", "public.is_ok(a)")]
    [DataRow("public", "public.is_ok(a)", "is_ok(a)")]
    [DataRow("app", "public.is_ok(a)", "public.is_ok(a)")]
    [DataRow("public", "a::small > 0", "a::public.small > 0")]
    [DataRow("public", "abs(a) > 0", "pg_catalog.abs(a) > 0")]
    public void TheSearchPathsSchemaIsNoChange(string schema, string live, string project)
        => Assert.IsEmpty(Modified(schema, live, project));

    [TestMethod]
    [DataRow("is_ok(a)", "app.is_ok(a)")]
    [DataRow("app.is_ok(a)", "public.is_ok(a)")]
    [DataRow("is_ok(a)", "public.other(a)")]
    public void AnotherFunctionIsAChange(string live, string project)
        => Assert.HasCount(1, Modified("public", live, project));

    [TestMethod]
    public void TheSameRenderingSettlesWhatTheCheckUses()
    {
        // A table outside public: the live form's unqualified name is public's, which the lists alone cannot know.
        Assert.IsEmpty(Modified("app", "is_ok(a)", "public.is_ok(a)", "is_ok(a)", "is_ok(a)"));
        Assert.HasCount(1, Modified("app", "is_ok(a)", "app.is_ok(a)", "is_ok(a)", "app.is_ok(a)"));

        // A public function named like a built-in one: PostgreSQL qualifies only the former.
        Assert.HasCount(1, Modified("public", "abs(a) > 0", "public.abs(a) > 0", "(abs(a) > 0)", "(public.abs(a) > 0)"));
    }

    private static IReadOnlyList<SemanticObjectModification<ConstraintDefinition>> Modified(string schema, string live, string project, string? liveRendering = null, string? projectRendering = null)
        => new DiffEngine().Execute(Build(schema, live, liveRendering), Build(schema, project, projectRendering)).ModifiedConstraints;

    private static DatabaseModel Build(string schema, string check, string? rendering)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(Prelude + $"CREATE TABLE {schema}.t (a integer, CONSTRAINT c CHECK ({check}));")]);
        model.Constraints = model.Constraints.ToDictionary(static entry => entry.Key, entry => entry.Value with { ServerRenderedCheck = rendering }, StringComparer.Ordinal);
        return model;
    }
}

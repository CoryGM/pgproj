using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-426: a <c>GRANT</c> or <c>REVOKE</c> naming a function or procedure without an argument list means the schema's one routine of that name, as PostgreSQL
/// resolves it. Before, it was keyed as the routine with no arguments, so <c>publish</c> granted on a function that does not exist (42883), as Supabase's
/// slack-clone example's <c>grant execute on function public.custom_access_token_hook to supabase_auth_admin</c> did.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class GrantRoutineResolutionTests
{
    private const string Hook = "create function public.hook(event jsonb) returns jsonb language sql stable as $$ select event $$;\n";

    [TestMethod]
    public void AFunctionWrittenWithoutArgumentsIsTheSchemasOneFunctionOfThatName()
    {
        var model = Build(Hook + "grant execute on function public.hook to r;");

        Assert.AreEqual("function:public.hook(jsonb)->r", Describe(model).Single());
        CollectionAssert.AreEqual(new[] { "jsonb" }, model.Grants.Values.Single().ObjectArgumentTypes.ToArray());
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity >= SemanticDiagnosticSeverity.Warning), Messages(model));
    }

    [TestMethod]
    public void TheGrantIsTheSameAsOneThatWritesTheArgumentTypes()
    {
        var written = Build(Hook + "grant execute on function public.hook(jsonb) to r;");
        var unwritten = Build(Hook + "grant execute on function hook to r;");

        Assert.AreEqual(written.Grants.Keys.Single(), unwritten.Grants.Keys.Single());
    }

    [TestMethod]
    [DataRow("integer[]")]
    [DataRow("integer[][]")]
    [DataRow("integer[3][3]")]
    [DataRow("integer ARRAY")]
    public void AnArrayArgumentIsOneTypeWhateverItsDimensions(string written)
    {
        // G-447: f(integer[][]) was a function the project does not declare.
        var model = Build("create function public.f(a integer[][]) returns integer language sql as $$ select 1 $$; "
            + "create function public.f(a integer) returns integer language sql as $$ select 1 $$; "
            + $"grant execute on function public.f({written}) to r; alter function public.f({written}) owner to r;");

        Assert.AreEqual("function:public.f(int4[])->r", Describe(model).Single());
        Assert.IsTrue(model.Functions.ContainsKey("public.f(int4[])"));
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity >= SemanticDiagnosticSeverity.Warning), Messages(model));
    }

    [TestMethod]
    public void TheFunctionMayBeInALaterFile()
    {
        var parser = new PgQueryParser();
        var model = new SemanticPipeline().Execute([parser.Parse("grant execute on function public.hook to r;"), parser.Parse(Hook)]);

        Assert.AreEqual("function:public.hook(jsonb)->r", Describe(model).Single());
    }

    [TestMethod]
    public void ARevokeFromPublicIsResolvedTheSameWay()
    {
        var model = Build(Hook + "revoke execute on function public.hook from public;");

        var revoke = model.Grants.Values.Single();
        Assert.IsTrue(revoke.RevokesDefault);
        Assert.AreEqual("function:public.hook(jsonb)", revoke.ObjectKey);
    }

    [TestMethod]
    public void AProcedureAndAnAggregateAreResolved()
    {
        var model = Build("""
            create procedure public.p(a integer, b text) language sql as $$ select 1 $$;
            create aggregate public.agg(integer) (sfunc = int4pl, stype = integer);
            grant execute on procedure public.p to r;
            grant execute on function public.agg to r;
            """);

        CollectionAssert.AreEqual(new[] { "function:public.agg(int4)->r", "procedure:public.p(int4,text)->r" }, Describe(model));
    }

    [TestMethod]
    public void TwoRoutinesOfThatNameAreAnError()
    {
        // PostgreSQL: function name "public.f" is not unique (42725).
        var model = Build("""
            create function public.f(a integer) returns integer language sql as $$ select a $$;
            create function public.f(a text) returns text language sql as $$ select a $$;
            grant execute on function public.f to r;
            """);

        Assert.IsEmpty(model.Grants);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains("is not unique", StringComparison.Ordinal)), Messages(model));
    }

    [TestMethod]
    public void AFunctionAndAProcedureOfThatNameAreEachFoundByTheKindNamed()
    {
        // PostgreSQL narrows by the kind named first (checked on 18): ON FUNCTION h is the function, ON PROCEDURE h the procedure; only ON ROUTINE h is not unique.
        var model = Build("""
            create function public.h(a text) returns text language sql as $$ select a $$;
            create procedure public.h(a integer) language sql as $$ select 1 $$;
            grant execute on function public.h to r;
            grant execute on procedure public.h to s;
            """);

        CollectionAssert.AreEqual(new[] { "function:public.h(text)->r", "procedure:public.h(int4)->s" }, Describe(model));
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity >= SemanticDiagnosticSeverity.Warning), Messages(model));
    }

    [TestMethod]
    public void OnFunctionNamingAProcedureIsAnError()
    {
        var model = Build("""
            create procedure public.p(a integer) language sql as $$ select 1 $$;
            grant execute on function public.p to r;
            """);

        Assert.IsEmpty(model.Grants);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains("could not find a function named \"public.p\"", StringComparison.Ordinal)), Messages(model));
    }

    [TestMethod]
    public void OnProcedureNamingAFunctionIsAnError()
    {
        var model = Build(Hook + "grant execute on procedure public.hook to r;");

        Assert.IsEmpty(model.Grants);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains("could not find a procedure named \"public.hook\"", StringComparison.Ordinal)), Messages(model));
    }

    [TestMethod]
    public void ARoutineTheProjectDoesNotDeclareIsAWarning()
    {
        var model = Build("grant execute on function public.from_an_extension to r;");

        Assert.IsEmpty(model.Grants);
        Assert.IsTrue(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning && diagnostic.Message.Contains("write the argument types", StringComparison.Ordinal)), Messages(model));
    }

    [TestMethod]
    public void AnEmptyArgumentListIsStillTheFunctionWithNoArguments()
    {
        var model = Build(Hook + "create function public.hook() returns jsonb language sql as $$ select '{}'::jsonb $$;\ngrant execute on function public.hook() to r;");

        Assert.AreEqual("function:public.hook()->r", Describe(model).Single());
    }

    [TestMethod]
    public void AnExcludedGrantIsNotResolved()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("grant execute on function public.missing to r;")], excludeGrants: true);

        Assert.IsEmpty(model.Grants);
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Source == "GrantRoutineResolution"), Messages(model));
    }

    private static string[] Describe(DatabaseModel model)
        => model.Grants.Values.Select(static grant => $"{grant.ObjectKey}->{grant.Grantee}").Order(StringComparer.Ordinal).ToArray();

    private static string Messages(DatabaseModel model) => string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

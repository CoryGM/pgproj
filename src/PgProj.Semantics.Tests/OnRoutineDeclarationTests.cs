using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-429: <c>GRANT</c>, <c>REVOKE ... FROM PUBLIC</c>, and <c>COMMENT ON ROUTINE</c> name a function, an aggregate, or a procedure, and are read as the statement written
/// for that kind (<c>ON FUNCTION</c> for a function or an aggregate, <c>ON PROCEDURE</c> for a procedure). Without an argument list, the name must be unique among all
/// three kinds, as PostgreSQL requires (checked on PostgreSQL 18). Before, all three statements were warned about and ignored.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OnRoutineDeclarationTests
{
    private const string Routines = """
        create function public.f(a integer) returns integer language sql as $$ select a $$;
        create procedure public.pr(a integer) language sql as $$ select 1 $$;
        create aggregate public.ag(integer) (sfunc = int4pl, stype = integer);
        create function public.h(a integer) returns integer language sql as $$ select a $$;
        create procedure public.h(a text) language sql as $$ select 1 $$;

        """;

    [TestMethod]
    [DataRow("grant execute on routine public.f(integer) to r;", "grant execute on function public.f(integer) to r;")]
    [DataRow("grant execute on routine public.f to r;", "grant execute on function public.f(integer) to r;")]
    [DataRow("grant execute on routine pr to r;", "grant execute on procedure public.pr(integer) to r;")]
    [DataRow("grant all on routine public.ag(int4) to r;", "grant all on function public.ag(integer) to r;")]
    [DataRow("grant execute on routine public.h(text) to r;", "grant execute on procedure public.h(text) to r;")]
    public void AGrantOnARoutineIsTheGrantWrittenForItsKind(string onRoutine, string forItsKind)
    {
        var routine = Build(Routines + onRoutine);
        var kind = Build(Routines + forItsKind);

        CollectionAssert.AreEqual(kind.Grants.Keys.Order(StringComparer.Ordinal).ToArray(), routine.Grants.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.IsNotEmpty(routine.Grants);
        AssertNoWarnings(routine);
    }

    [TestMethod]
    public void OneStatementNamingAFunctionAndAProcedureGrantsOnEach()
    {
        var model = Build(Routines + "grant execute on routine public.f(integer), public.pr(integer) to r;");

        CollectionAssert.AreEqual(new[] { "function:public.f(int4)->r", "procedure:public.pr(int4)->r" }, Describe(model));
    }

    [TestMethod]
    public void ARevokeFromPublicOnARoutineIsARevokedDefault()
    {
        var model = Build(Routines + "revoke execute on routine public.pr from public;");

        var grant = model.Grants.Values.Single();
        Assert.IsTrue(grant.RevokesDefault);
        Assert.AreEqual("procedure:public.pr(int4)", grant.ObjectKey);
    }

    [TestMethod]
    public void ANameAFunctionAndAProcedureShareIsNotUniqueToRoutine()
    {
        // PostgreSQL: routine name "public.h" is not unique; ON FUNCTION h and ON PROCEDURE h are not ambiguous.
        var model = Build(Routines + "grant execute on routine public.h to r;");

        Assert.IsEmpty(model.Grants);
        AssertError(model, "routine name \"public.h\" is not unique");
        Assert.HasCount(1, Build(Routines + "grant execute on function public.h to r;").Grants);
    }

    [TestMethod]
    public void ARoutineTheProjectDoesNotDeclareIsAWarning()
    {
        var withTypes = Build(Routines + "grant execute on routine public.missing(integer) to r;");
        var withoutTypes = Build(Routines + "grant execute on routine public.missing to r;");

        Assert.IsEmpty(withTypes.Grants);
        AssertWarning(withTypes, "names no routine the project declares");
        Assert.IsEmpty(withoutTypes.Grants);
        AssertWarning(withoutTypes, "names no routine the project declares");
    }

    [TestMethod]
    public void TheRoutineMayBeInALaterFile()
    {
        var parser = new PgQueryParser();
        var model = new SemanticPipeline().Execute([parser.Parse("grant execute on routine public.pr to r; comment on routine public.pr is 'later';"), parser.Parse(Routines)]);

        Assert.AreEqual("procedure:public.pr(int4)->r", Describe(model).Single());
        Assert.AreEqual("later", model.Procedures.Values.Single(static procedure => procedure.Name == "pr").Comment);
    }

    [TestMethod]
    public void ACommentOnARoutineIsTheRoutinesOfEachKind()
    {
        var model = Build(Routines + """
            comment on routine public.f(integer) is 'the function';
            comment on routine public.pr is 'the procedure';
            comment on routine public.ag(integer) is 'the aggregate';
            comment on routine public.h(text) is 'the procedure h';
            """);

        Assert.AreEqual("the function", model.Functions.Values.Single(static function => function.Name == "f").Comment);
        Assert.AreEqual("the procedure", model.Procedures.Values.Single(static procedure => procedure.Name == "pr").Comment);
        Assert.AreEqual("the aggregate", model.Aggregates.Values.Single().Comment);
        Assert.AreEqual("the procedure h", model.Procedures.Values.Single(static procedure => procedure.Name == "h").Comment);
        Assert.IsNull(model.Functions.Values.Single(static function => function.Name == "h").Comment);
        AssertNoWarnings(model);
    }

    [TestMethod]
    public void ACommentOnARoutineWhoseNameIsNotUniqueIsAnError()
    {
        var model = Build(Routines + "comment on routine public.h is 'which?';");

        AssertError(model, "routine name \"public.h\" is not unique");
        Assert.IsTrue(model.Functions.Values.Concat<ISemanticNode>(model.Procedures.Values).All(static node => node switch
        {
            FunctionDefinition function => function.Comment is null,
            ProcedureDefinition procedure => procedure.Comment is null,
            _ => true,
        }));
    }

    [TestMethod]
    public void TheSameCommentWrittenOnRoutineOrForItsKindIsTheSameModel()
    {
        var routine = Build(Routines + "comment on routine public.f is 'x';");
        var function = Build(Routines + "comment on function public.f(integer) is 'x';");

        Assert.AreEqual(function.Functions.Values.Single(static f => f.Name == "f").Comment, routine.Functions.Values.Single(static f => f.Name == "f").Comment);
    }

    private static void AssertNoWarnings(DatabaseModel model)
        => Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity >= SemanticDiagnosticSeverity.Warning), Messages(model));

    private static void AssertError(DatabaseModel model, string text)
        => Assert.IsTrue(model.Diagnostics.Any(diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains(text, StringComparison.Ordinal)), Messages(model));

    private static void AssertWarning(DatabaseModel model, string text)
        => Assert.IsTrue(model.Diagnostics.Any(diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning && diagnostic.Message.Contains(text, StringComparison.Ordinal)), Messages(model));

    private static string[] Describe(DatabaseModel model)
        => model.Grants.Values.Select(static grant => $"{grant.ObjectKey}->{grant.Grantee}").Order(StringComparer.Ordinal).ToArray();

    private static string Messages(DatabaseModel model) => string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

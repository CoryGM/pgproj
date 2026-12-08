using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-427: <c>COMMENT ON FUNCTION</c> and <c>COMMENT ON PROCEDURE</c> reach the routine PostgreSQL picks, wherever it is declared, and nothing else. Before, a name
/// that was not unique, a signature no routine has, or <c>f()</c> fell back to the first routine of that name; a comment in a file before its routine was lost;
/// and one naming a routine the project does not declare was dropped without a word. Each PostgreSQL refusal named here was checked on PostgreSQL 18.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RoutineCommentDeclarationTests
{
    private const string Overloads = """
        create function public.f(a integer) returns integer language sql as $$ select a $$;
        create function public.f(a text) returns text language sql as $$ select a $$;
        create function public.g(a integer) returns integer language sql as $$ select a $$;

        """;

    [TestMethod]
    public void ANameWithoutArgumentsIsTheSchemasOneFunctionOfThatName()
    {
        var model = Build(Overloads + "comment on function public.g is 'the g';");

        Assert.AreEqual("the g", model.Functions["public.g(int4)"].Comment);
        AssertNoWarnings(model);
    }

    [TestMethod]
    [DataRow("integer[]")]
    [DataRow("int[]")]
    [DataRow("a integer[]")]
    [DataRow("integer[][]")]
    [DataRow("integer[3]")]
    public void AnArrayArgumentIsTheArrayOverload(string written)
    {
        // G-444: the comment landed on f(integer). PostgreSQL ignores the number of dimensions and their sizes.
        var model = Build(Overloads + "create function public.f(a integer[]) returns integer language sql as $$ select 1 $$;\n"
            + $"comment on function public.f({written}) is 'the array f';\ncomment on function public.f(integer) is 'the integer f';");

        Assert.AreEqual("the array f", model.Functions["public.f(int4[])"].Comment);
        Assert.AreEqual("the integer f", model.Functions["public.f(int4)"].Comment);
        AssertNoWarnings(model);
    }

    [TestMethod]
    public void AnArrayArgumentNoFunctionHasCommentsNothing()
    {
        var model = Build(Overloads + "comment on function public.g(integer[]) is 'no such g';");

        Assert.IsNull(model.Functions["public.g(int4)"].Comment);
        AssertWarning(model, "the project does not declare it");
    }

    [TestMethod]
    public void ANameThatIsNotUniqueIsAnErrorAndCommentsNothing()
    {
        // PostgreSQL: function name "public.f" is not unique.
        var model = Build(Overloads + "comment on function public.f is 'which?';");

        Assert.IsNull(model.Functions["public.f(int4)"].Comment);
        Assert.IsNull(model.Functions["public.f(text)"].Comment);
        AssertError(model, "function name \"public.f\" is not unique");
    }

    [TestMethod]
    public void ArgumentTypesNoFunctionHasCommentNothing()
    {
        // PostgreSQL: function public.g(text) does not exist. Before, the comment fell back to g(integer).
        var model = Build(Overloads + "comment on function public.g(text) is 'no such g';");

        Assert.IsNull(model.Functions["public.g(int4)"].Comment);
        AssertWarning(model, "the project does not declare it");
    }

    [TestMethod]
    public void EmptyParenthesesAreTheRoutineWithNoArguments()
    {
        // PostgreSQL: function public.g() does not exist; and with a g() as well, the comment is that one's.
        var none = Build(Overloads + "comment on function public.g() is 'no g()';");
        Assert.IsNull(none.Functions["public.g(int4)"].Comment);

        var both = Build(Overloads + "create function public.g() returns integer language sql as $$ select 1 $$;\ncomment on function public.g() is 'the g()';");
        Assert.AreEqual("the g()", both.Functions["public.g()"].Comment);
        Assert.IsNull(both.Functions["public.g(int4)"].Comment);
    }

    [TestMethod]
    public void AFunctionAndAProcedureOfOneNameAreEachFoundByTheKindNamed()
    {
        var model = Build("""
            create function public.h(a text) returns text language sql as $$ select a $$;
            create procedure public.h(a integer) language sql as $$ select 1 $$;
            comment on function public.h is 'the function';
            comment on procedure public.h is 'the procedure';
            """);

        Assert.AreEqual("the function", model.Functions["public.h(text)"].Comment);
        Assert.AreEqual("the procedure", model.Procedures["public.h(int4)"].Comment);
        AssertNoWarnings(model);
    }

    [TestMethod]
    public void OnFunctionNamingOnlyAProcedureIsAnError()
    {
        // PostgreSQL: could not find a function named "public.p"; with its argument types: public.p(integer) is not a function.
        var bare = Build("create procedure public.p(a integer) language sql as $$ select 1 $$;\ncomment on function public.p is 'x';");
        Assert.IsNull(bare.Procedures.Values.Single().Comment);
        AssertError(bare, "could not find a function named \"public.p\"");

        var withArguments = Build("create procedure public.p(a integer) language sql as $$ select 1 $$;\ncomment on function public.p(integer) is 'x';");
        Assert.IsNull(withArguments.Procedures.Values.Single().Comment);
        AssertError(withArguments, "is not a function");
    }

    [TestMethod]
    public void ACommentInAnEarlierFileReachesItsRoutine()
    {
        var parser = new PgQueryParser();
        var model = new SemanticPipeline().Execute(
        [
            parser.Parse("comment on function public.g(integer) is 'from the first file'; comment on procedure public.p is 'p too';"),
            parser.Parse(Overloads + "create procedure public.p(a integer) language sql as $$ select 1 $$;"),
        ]);

        Assert.AreEqual("from the first file", model.Functions["public.g(int4)"].Comment);
        Assert.AreEqual("p too", model.Procedures["public.p(int4)"].Comment);
    }

    [TestMethod]
    public void ARoutineTheProjectDoesNotDeclareIsAWarning()
    {
        var model = Build("comment on function public.from_an_extension is 'x';");

        AssertWarning(model, "COMMENT ON FUNCTION public.from_an_extension: the project does not declare it");
    }

    [TestMethod]
    public void ASignatureWrittenWithAnotherSpellingStillMatches()
    {
        var model = Build(Overloads + "comment on function public.f(int4) is 'the integer f'; comment on function f(pg_catalog.text) is 'the text f';");

        Assert.AreEqual("the integer f", model.Functions["public.f(int4)"].Comment);
        Assert.AreEqual("the text f", model.Functions["public.f(text)"].Comment);
        AssertNoWarnings(model);
    }

    private static void AssertNoWarnings(DatabaseModel model)
        => Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity >= SemanticDiagnosticSeverity.Warning), Messages(model));

    private static void AssertError(DatabaseModel model, string text)
        => Assert.IsTrue(model.Diagnostics.Any(diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error && diagnostic.Message.Contains(text, StringComparison.Ordinal)), Messages(model));

    private static void AssertWarning(DatabaseModel model, string text)
        => Assert.IsTrue(model.Diagnostics.Any(diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning && diagnostic.Message.Contains(text, StringComparison.Ordinal)), Messages(model));

    private static string Messages(DatabaseModel model) => string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

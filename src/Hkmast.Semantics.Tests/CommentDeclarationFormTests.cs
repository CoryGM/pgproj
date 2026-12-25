// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What the comment declarations say and keep: a routine comment PostgreSQL refuses names the statement to write instead (G-427, G-429) and is placed at the comment;
/// an empty comment on a schema, a trigger or a policy is none (G-160, G-163, G-164); and a schema only commented on is placed at its comment.
/// </summary>
[TestClass]
public sealed class CommentDeclarationFormTests
{
    [TestMethod]
    public void AnAmbiguousFunctionCommentSuggestsProcedureToo()
    {
        var error = Error(Build("CREATE FUNCTION public.f(a int) RETURNS int LANGUAGE sql AS 'select 1'; CREATE FUNCTION public.f(a text) RETURNS int LANGUAGE sql AS 'select 1'; "
            + "COMMENT ON FUNCTION public.f IS 'x';"));

        StringAssert.StartsWith(error.Message, "COMMENT ON FUNCTION public.f: ");
        StringAssert.EndsWith(error.Message, ", so PostgreSQL refuses it. Write the argument types, or COMMENT ON PROCEDURE for a procedure.");
    }

    [TestMethod]
    public void AnAmbiguousProcedureCommentSuggestsFunctionToo()
    {
        var error = Error(Build("CREATE PROCEDURE public.p(a int) LANGUAGE sql AS 'select 1'; CREATE PROCEDURE public.p(a text) LANGUAGE sql AS 'select 1'; "
            + "COMMENT ON PROCEDURE public.p IS 'x';"));

        StringAssert.EndsWith(error.Message, ", so PostgreSQL refuses it. Write the argument types, or COMMENT ON FUNCTION for a function.");
    }

    [TestMethod]
    public void AnAmbiguousRoutineCommentSuggestsOnlyTheArgumentTypes()
    {
        var error = Error(Build("CREATE FUNCTION public.f(a int) RETURNS int LANGUAGE sql AS 'select 1'; CREATE FUNCTION public.f(a text) RETURNS int LANGUAGE sql AS 'select 1'; "
            + "COMMENT ON ROUTINE public.f IS 'x';"));

        StringAssert.EndsWith(error.Message, ", so PostgreSQL refuses it. Write the argument types.");
    }

    [TestMethod]
    public void AnUnqualifiedRoutineCommentIsShownWithItsSchema()
    {
        var warning = Build("COMMENT ON FUNCTION nosuch IS 'x';").Diagnostics.Single(static d => d.Source == "RoutineCommentDeclarations");

        Assert.AreEqual("COMMENT ON FUNCTION public.nosuch: the project does not declare it, so the comment is ignored.", warning.Message);
    }

    [TestMethod]
    public void ARoutineCommentsDiagnosticIsPlacedAtTheComment()
    {
        var warning = Build("CREATE TABLE public.t (a int);\n\nCOMMENT ON FUNCTION public.nosuch IS 'x';", "comments.sql")
            .Diagnostics.Single(static d => d.Source == "RoutineCommentDeclarations");

        Assert.AreEqual("comments.sql", warning.Location?.FilePath);
        Assert.AreEqual(3, warning.Location?.Line);
    }

    [TestMethod]
    public void AnEmptySchemaCommentIsNone()
    {
        var schema = Build("CREATE SCHEMA app; COMMENT ON SCHEMA app IS '';").SchemaDefinitions[SchemaKeys.Create("app")];

        Assert.IsNull(schema.Comment);
        Assert.IsTrue(schema.IsCommentStated);
    }

    [TestMethod]
    public void ASchemaOnlyCommentedOnKeepsItsCommentAsItsDeclaration()
    {
        var schema = Build("CREATE TABLE public.t (a int);\nCOMMENT ON SCHEMA app IS 'x';", "comments.sql").SchemaDefinitions[SchemaKeys.Create("app")];

        Assert.IsNotNull(schema.DeclarationNode);
        Assert.AreEqual(2, schema.DeclarationNode.Range?.Line);
    }

    [TestMethod]
    public void AnEmptyTriggerOrPolicyCommentIsNone()
    {
        var model = Build("CREATE TABLE public.t (a int); CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$; "
            + "CREATE TRIGGER tr BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf(); CREATE POLICY p ON public.t USING (true); "
            + "COMMENT ON TRIGGER tr ON public.t IS ''; COMMENT ON POLICY p ON public.t IS '';");

        var trigger = model.Triggers.Values.Single();
        Assert.IsNull(trigger.Comment);
        Assert.IsTrue(trigger.CommentStated);
        var policy = model.Policies.Values.Single();
        Assert.IsNull(policy.Comment);
        Assert.IsTrue(policy.CommentStated);
    }

    private static SemanticDiagnostic Error(DatabaseModel model)
        => model.Diagnostics.Single(static d => d.Source == "RoutineCommentDeclarations" && d.Severity == SemanticDiagnosticSeverity.Error);

    private static DatabaseModel Build(string sql, string? filePath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = filePath }]);
}

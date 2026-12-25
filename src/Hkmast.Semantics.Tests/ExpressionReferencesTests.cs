// G-460 (package P1)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="ExpressionReferences"/> and <see cref="ExpressionCollations"/> read from expression trees for ordering (G-460): the relations a
/// subquery reads, as written (qualified or not); the collations named in a routine's body when the routine has no signature; and their arguments
/// checked.
/// </summary>
[TestClass]
public sealed class ExpressionReferencesTests
{
    [TestMethod]
    public void TheirArgumentsAreChecked()
    {
        var model = DatabaseModel.Empty;

        Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionReferences.Of(null!, "app", []));
        Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionReferences.Of(model, "app", null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionReferences.Of(model, "app", [], null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionReferences.OfQueries(null!, "app", []));
        Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionReferences.OfQueries(model, "app", null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionReferences.OfQueries(model, "app", [], null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionCollations.Of(null!));
        Assert.AreEqual("names", Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionReferences.Operators(model, "app", null!)).ParamName);
        Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => ExpressionReferences.Operators(null!, "app", [])).ParamName);
    }

    [TestMethod]
    public void ASubquerysRelationsAreAsWritten()
    {
        var policy = new PgQueryParser().Parse("""
            CREATE POLICY pol ON app.c USING (EXISTS (SELECT 1 FROM app.p JOIN q ON q.id = p.id WHERE app.f(p.x)));
            """).Nodes.OfType<PolicyNode>().Single();

        var names = ExpressionReferences.OfQueries(DatabaseModel.Empty, "app", [policy.UsingExpressionAst, null, " "]);

        CollectionAssert.AreEqual(new[] { "app.p", "q" }, names.Relations.ToArray());
        CollectionAssert.AreEqual(new[] { "app.f" }, names.Functions.ToArray());
    }

    [TestMethod]
    public void ARoutineWithNoSignatureStillHasItsBodysCollations()
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse("""
            CREATE SCHEMA app;
            CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
            CREATE FUNCTION app.f(a text DEFAULT 'x' COLLATE app.ci) RETURNS text LANGUAGE sql AS $$ SELECT 'a' COLLATE app.ci $$;
            """)]);
        var function = model.Functions.Values.Single();
        var unsigned = function with { DeclarationNode = ((FunctionNode)function.DeclarationNode!) with { Signature = null } };

        CollectionAssert.AreEqual(new[] { "app.ci" }, ExpressionCollations.Of(unsigned).ToArray());
        CollectionAssert.AreEqual(new[] { "app.ci" }, ExpressionCollations.Of(function).ToArray());
    }
}

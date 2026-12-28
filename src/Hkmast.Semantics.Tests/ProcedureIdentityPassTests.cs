// G-460 (package P3)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): <see cref="ProcedureIdentityPass"/> marks only the procedures that share their own name with one that has an <c>OUT</c> parameter (G-232),
/// and <see cref="ProcedureDefinition"/>'s kind and argument list without a signature.
/// </summary>
[TestClass]
public sealed class ProcedureIdentityPassTests
{
    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    [TestMethod]
    public void ANullModelIsRefused()
        => Assert.AreEqual("model", Assert.ThrowsExactly<ArgumentNullException>(() => new ProcedureIdentityPass().Execute(null!)).ParamName);

    [TestMethod]
    public void ProceduresOfDifferentNamesAreNotMarked()
    {
        var model = Build("CREATE PROCEDURE public.p(OUT a int, IN b int) LANGUAGE sql AS 'SELECT 1'; CREATE PROCEDURE public.q(b int) LANGUAGE sql AS 'SELECT 1';");

        Assert.IsFalse(model.Procedures.Values.Any(static procedure => procedure.UsesFullIdentity), string.Join(", ", model.Procedures.Keys));
    }

    [TestMethod]
    public void OnlyTheOverloadsOfTheSharedNameAreMarked()
    {
        var model = Build("""
            CREATE PROCEDURE public.p(IN a int, IN b int, IN c int) LANGUAGE sql AS 'SELECT 1';
            CREATE PROCEDURE public.p(OUT a int, IN b int, IN c int) LANGUAGE sql AS 'SELECT 2';
            CREATE PROCEDURE public.q(b int) LANGUAGE sql AS 'SELECT 1';
            """);

        Assert.HasCount(2, model.Procedures.Values.Where(static procedure => procedure.Name == "p").ToArray(), string.Join(", ", model.Procedures.Keys));
        Assert.IsTrue(model.Procedures.Values.Where(static procedure => procedure.Name == "p").All(static procedure => procedure.UsesFullIdentity), string.Join(", ", model.Procedures.Keys));
        Assert.IsFalse(model.Procedures["public.q(int4)"].UsesFullIdentity);
    }

    [TestMethod]
    public void AProcedureIsOfKindProcedureAndHasNoArgumentListWithoutASignature()
    {
        var procedure = Build("CREATE PROCEDURE public.p(b int) LANGUAGE sql AS 'SELECT 1';").Procedures.Values.Single();

        Assert.AreEqual("Procedure", procedure.Kind);
        Assert.AreEqual(string.Empty, (procedure with { Signature = null }).ArgumentIdentitySql);
    }
}

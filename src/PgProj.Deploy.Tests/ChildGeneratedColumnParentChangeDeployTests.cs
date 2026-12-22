using static PgProj.Deploy.Tests.GeneratorScenario;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-464: an <c>INHERITS</c> child's own generated column around a change to its parent. A child column renamed and made ordinary was renamed after the parent
/// dropped the column it used (2BP01); one re-pointed at a column the child adds was changed after the parent dropped the old one (2BP01); and a child's own
/// expression was replaced by the parent's when the parent's column was made again, so it never converged: the parent's is now dropped alone (<c>ONLY</c>),
/// leaving the child's, and merges with it when added again.
/// </summary>
[TestClass]
public sealed class ChildGeneratedColumnParentChangeDeployTests
{
    [TestMethod]
    public void AChildColumnRenamedAndMadeOrdinaryStopsBeingGeneratedBeforeTheParentDropsWhatItUsed()
    {
        var script = Script(
            "CREATE TABLE public.p (id int, n int); CREATE TABLE public.t (z int, g int GENERATED ALWAYS AS (n * 2) STORED) INHERITS (public.p);",
            "CREATE TABLE public.p (id int); CREATE TABLE public.t (z int,\n-- @renamed-from: g\nh int) INHERITS (public.p);");

        var dropExpression = At(script, "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;");
        var dropParentColumn = At(script, "ALTER TABLE \"public\".\"p\" DROP COLUMN \"n\";");
        var rename = At(script, "ALTER TABLE \"public\".\"t\" RENAME COLUMN \"g\" TO \"h\";");
        Assert.IsGreaterThanOrEqualTo(0, dropExpression, script);
        Assert.IsGreaterThan(dropExpression, dropParentColumn, script);
        Assert.IsGreaterThan(dropParentColumn, rename, script);
        Assert.AreEqual(1, Count(script, "DROP EXPRESSION"), script);
    }

    [TestMethod]
    public void AChildColumnRePointedAtAColumnTheChildAddsIsChangedBeforeTheParentDropsTheOldOne()
    {
        var script = Script(
            "CREATE TABLE public.p (id int, a int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (x int GENERATED ALWAYS AS (a * 5) STORED) INHERITS (public.p);",
            "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (m int DEFAULT 4, x int GENERATED ALWAYS AS (id * m) STORED) INHERITS (public.p);");

        var addM = At(script, "ALTER TABLE \"public\".\"k\" ADD COLUMN \"m\"");
        var setExpression = At(script, "SET EXPRESSION AS");
        var dropA = At(script, "ALTER TABLE \"public\".\"p\" DROP COLUMN \"a\";");
        Assert.IsGreaterThanOrEqualTo(0, addM, script);
        Assert.IsGreaterThan(addM, setExpression, script);
        Assert.IsGreaterThan(setExpression, dropA, script);
        Assert.AreEqual(1, Count(script, "ADD COLUMN \"m\""), script);
    }

    [TestMethod]
    public void AChildsOwnExpressionIsKeptWhileOnlyTheParentsColumnIsMadeAgain()
    {
        var script = Script(
            "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (z int) INHERITS (public.p);",
            "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.k (z int, x int GENERATED ALWAYS AS (id * 2) STORED) INHERITS (public.p);");

        var dropParentOnly = At(script, "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"x\";");
        var addParent = At(script, "ALTER TABLE \"public\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;");
        Assert.IsGreaterThanOrEqualTo(0, dropParentOnly, script);
        Assert.IsGreaterThan(dropParentOnly, addParent, script);
        Assert.AreEqual(-1, At(script, "\"public\".\"k\" DROP COLUMN"), script);
    }

    private static int At(string script, string text) => script.IndexOf(text, StringComparison.Ordinal);

    private static int Count(string script, string text) => script.Split(text).Length - 1;
}

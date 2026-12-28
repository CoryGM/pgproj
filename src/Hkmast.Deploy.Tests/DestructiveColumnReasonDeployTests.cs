// G-459 (package P2)
using static Hkmast.Deploy.Tests.P2DeploySupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-35's reasons for a table's change that can lose data, at their edges: a rename annotation that names no column, or a column another rename claimed, or one
/// still in the project, is no rename; a generated column made ordinary keeps its values only if its type keeps them; a generated column changed, or one made
/// generated, loses nothing here.
/// </summary>
[TestClass]
public sealed class DestructiveColumnReasonDeployTests
{
    [TestMethod]
    public void ARenameFromNoColumnOrFromOneStillThereIsAnAddedColumn()
    {
        var batch = Batch("CREATE TABLE public.t (a int, b text);", "CREATE TABLE public.t (a int, b text,\n-- @renamed-from: a\nc int,\n-- @renamed-from: nosuch\nd smallint);");

        Assert.AreEqual("ALTER TABLE \"public\".\"t\" ADD COLUMN \"c\" int;\nALTER TABLE \"public\".\"t\" ADD COLUMN \"d\" smallint;", Alters(batch).Single());
        Assert.IsEmpty(Reasons(batch));
    }

    [TestMethod]
    public void ASecondRenameFromTheSameColumnIsAnAddedColumn()
    {
        var batch = Batch("CREATE TABLE public.t (a int, b text);", "CREATE TABLE public.t (b text,\n-- @renamed-from: a\nc int,\n-- @renamed-from: a\nd smallint);");

        Assert.AreEqual("ALTER TABLE \"public\".\"t\" RENAME COLUMN \"a\" TO \"c\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"d\" smallint;", Alters(batch).Single());
        Assert.IsEmpty(Reasons(batch));
    }

    [TestMethod]
    public void AGeneratedColumnMadeOrdinaryUnderANarrowerTypeLosesValues()
    {
        var batch = Batch("CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED);", "CREATE TABLE public.t (a int, b smallint);");

        Assert.AreEqual("ALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" DROP EXPRESSION;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" TYPE smallint USING \"b\"::smallint;", Alters(batch).Single());
        CollectionAssert.AreEqual(new[] { "column \"b\" type changed (int4 -> int2)" }, Reasons(batch));
    }

    [TestMethod]
    public void AGeneratedColumnAddedAgainUnderANarrowerTypeLosesNothing()
        => Assert.IsEmpty(Reasons(Batch("CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED);", "CREATE TABLE public.t (a int, b smallint GENERATED ALWAYS AS (a * 3) STORED);")));

    [TestMethod]
    public void AnOrdinaryColumnMadeGeneratedUnderANarrowerTypeIsRefusedNotReportedLost()
        => Assert.IsEmpty(Reasons(Batch("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b smallint GENERATED ALWAYS AS (a * 3) STORED);")));

    private static string[] Reasons(OperationBatch batch) => batch.GetDestructiveOperations().SelectMany(static operation => operation.Reasons).ToArray();
}

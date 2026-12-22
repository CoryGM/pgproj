// G-459 (package P2)
using static PgProj.Deploy.Tests.P2DeploySupport;

namespace PgProj.Deploy.Tests;

/// <summary>
/// A sequence's options, and an identity column's, changed in place: each option the project states is written as it writes it, one it leaves out is set to
/// PostgreSQL's default, and ownership and persistence each take their own form.
/// </summary>
[TestClass]
public sealed class SequenceOptionAlterDeployTests
{
    [TestMethod]
    public void AStatedOptionIsWrittenAsTheProjectWritesIt()
    {
        var sql = Alter(
            "CREATE SEQUENCE public.s;",
            "CREATE SEQUENCE public.s INCREMENT BY 05000000000 MINVALUE 05000000000 START WITH 06000000000 CACHE 05000000000 MAXVALUE 09000000000 CYCLE;");

        Assert.AreEqual(
            "ALTER SEQUENCE \"public\".\"s\" INCREMENT BY 05000000000 MINVALUE 05000000000 MAXVALUE 09000000000 START WITH 06000000000 CACHE 05000000000 CYCLE;",
            sql);
    }

    [TestMethod]
    public void AnOptionLeftOutIsSetToPostgreSqlsDefault()
    {
        var sql = Alter("CREATE SEQUENCE public.s INCREMENT BY 5 MINVALUE 3 MAXVALUE 100 START WITH 7 CACHE 4 CYCLE;", "CREATE SEQUENCE public.s;");

        Assert.AreEqual("ALTER SEQUENCE \"public\".\"s\" INCREMENT BY 1 NO MINVALUE NO MAXVALUE START WITH 1 CACHE 1 NO CYCLE;", sql);
    }

    [TestMethod]
    public void ASequenceNoLongerOwnedIsOwnedByNone()
        => Assert.AreEqual(
            "ALTER SEQUENCE \"public\".\"s\" OWNED BY NONE;",
            Alter("CREATE TABLE public.t (id int); CREATE SEQUENCE public.s OWNED BY public.t.id;", "CREATE TABLE public.t (id int); CREATE SEQUENCE public.s;"));

    [TestMethod]
    public void ASequenceOwnedByAnotherColumnOfTheSameTableIsOwnedByIt()
        => Assert.AreEqual(
            "ALTER SEQUENCE \"public\".\"s\" OWNED BY public.t.\"b\";",
            Alter("CREATE TABLE public.t (id int, b int); CREATE SEQUENCE public.s OWNED BY public.t.id;", "CREATE TABLE public.t (id int, b int); CREATE SEQUENCE public.s OWNED BY public.t.b;"));

    [TestMethod]
    public void APersistenceAndACommentChangeAloneWriteNoAlterSequenceOptions()
        => Assert.AreEqual(
            "ALTER SEQUENCE \"public\".\"s\" SET LOGGED;\nCOMMENT ON SEQUENCE \"public\".\"s\" IS 'c';",
            Alter("CREATE UNLOGGED SEQUENCE public.s;", "CREATE SEQUENCE public.s; COMMENT ON SEQUENCE public.s IS 'c';"));

    [TestMethod]
    public void AnIdentitysStatedOptionsAreSetOnItsColumnAsWritten()
    {
        var sql = Alter(
            "CREATE TABLE public.t (id int GENERATED ALWAYS AS IDENTITY);",
            "CREATE TABLE public.t (id int GENERATED ALWAYS AS IDENTITY (INCREMENT BY 05000000000 MINVALUE 05000000000 MAXVALUE 09000000000 START WITH 06000000000 CACHE 05000000000 CYCLE));");

        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"id\" SET INCREMENT BY 05000000000 SET MINVALUE 05000000000 SET MAXVALUE 09000000000 SET START WITH 06000000000 SET CACHE 05000000000 SET CYCLE;",
            sql);
    }

    [TestMethod]
    public void AnIdentityStatedNoCycleIsSetNoCycle()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"id\" SET NO CYCLE;",
            Alter("CREATE TABLE public.t (id int GENERATED ALWAYS AS IDENTITY (CYCLE));", "CREATE TABLE public.t (id int GENERATED ALWAYS AS IDENTITY (NO CYCLE));"));

    [TestMethod]
    public void AnIdentitysOptionAndPersistenceChangeAreTwoStatements()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"id\" SET CACHE 5;\nALTER SEQUENCE \"public\".\"t_id_seq\" SET LOGGED;",
            Alter("CREATE UNLOGGED TABLE public.t (id int GENERATED ALWAYS AS IDENTITY);", "CREATE UNLOGGED TABLE public.t (id int GENERATED ALWAYS AS IDENTITY (LOGGED CACHE 5));"));

    [TestMethod]
    public void AnIdentitysPersistenceAloneIsAnAlterSequence()
        => Assert.AreEqual(
            "ALTER SEQUENCE \"public\".\"t_id_seq\" SET LOGGED;",
            Alter("CREATE UNLOGGED TABLE public.t (id int GENERATED ALWAYS AS IDENTITY);", "CREATE UNLOGGED TABLE public.t (id int GENERATED ALWAYS AS IDENTITY (LOGGED));"));

    [TestMethod]
    public void AnIdentityRetypedWithItsColumnHasNoOptionToChange()
    {
        var alters = Alters(Batch("CREATE TABLE public.t (id int GENERATED ALWAYS AS IDENTITY);", "CREATE TABLE public.t (id bigint GENERATED ALWAYS AS IDENTITY);"));

        CollectionAssert.AreEqual(
            new[]
            {
                "-- No changes to the options of identity sequence 'public.t_id_seq'.",
                "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"id\" TYPE bigint USING \"id\"::bigint;",
            },
            alters.ToArray(),
            string.Join("\n", alters));
    }
}

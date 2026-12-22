// G-459 (package P2)
using static Hkmast.Deploy.Tests.P2DeploySupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// What a table and a materialized view change in place: replica identity, storage parameters, row level security, access method, tablespace, comments, and a
/// column added, or a generated one added again, with what <c>ADD COLUMN</c> cannot say written after it.
/// </summary>
[TestClass]
public sealed class TableInPlaceAlterDeployTests
{
    private const string View = "CREATE TABLE public.t (a int); CREATE MATERIALIZED VIEW public.v ";

    [TestMethod]
    public void AMaterializedViewsCommentOptionsTablespaceAndAccessMethodAreEachChanged()
        => Assert.AreEqual(
            "COMMENT ON MATERIALIZED VIEW \"public\".\"v\" IS 'm';\nALTER MATERIALIZED VIEW \"public\".\"v\" SET (fillfactor = 80);\n"
                + "-- TODO: Materialized view \"public\".\"v\" no longer specifies a TABLESPACE. PostgreSQL has no ALTER MATERIALIZED VIEW ... RESET TABLESPACE; name the database's actual default tablespace explicitly.\n"
                + "ALTER MATERIALIZED VIEW \"public\".\"v\" SET ACCESS METHOD \"heap2\";",
            Alter(View + "WITH (fillfactor = 70) TABLESPACE ts AS SELECT a FROM public.t;", View + "USING heap2 WITH (fillfactor = 80) AS SELECT a FROM public.t; COMMENT ON MATERIALIZED VIEW public.v IS 'm';"));

    [TestMethod]
    public void AMaterializedViewGivenATablespaceIsMovedAndItsAccessMethodLeftOutIsLeftAlone()
        => Assert.AreEqual(
            "ALTER MATERIALIZED VIEW \"public\".\"v\" SET TABLESPACE \"ts\";",
            Alter(View + "USING heap2 AS SELECT a FROM public.t;", View + "TABLESPACE ts AS SELECT a FROM public.t;"));

    [TestMethod]
    public void AMaterializedViewsUnchangedColumnCommentIsNotSetAgain()
        => Assert.AreEqual(
            "COMMENT ON MATERIALIZED VIEW \"public\".\"v\" IS 'm';",
            Alter(
                View + "AS SELECT a FROM public.t; COMMENT ON COLUMN public.v.a IS 'c';",
                View + "AS SELECT a FROM public.t; COMMENT ON COLUMN public.v.a IS 'c'; COMMENT ON MATERIALIZED VIEW public.v IS 'm';"));

    [TestMethod]
    public void AReplicaIdentityStatedAsTheDefaultTheDatabaseHasIsNoChange()
        => Assert.AreEqual(
            "COMMENT ON TABLE \"public\".\"t\" IS 'c';",
            Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int); ALTER TABLE public.t REPLICA IDENTITY DEFAULT; COMMENT ON TABLE public.t IS 'c';"));

    [TestMethod]
    [DataRow("FULL", "DEFAULT")]
    [DataRow("DEFAULT", "NOTHING")]
    [DataRow("NOTHING", "FULL")]
    public void AReplicaIdentityStatedOtherwiseIsSet(string live, string project)
        => Assert.AreEqual(
            $"ALTER TABLE \"public\".\"t\" REPLICA IDENTITY {project};",
            Alter($"CREATE TABLE public.t (a int); ALTER TABLE public.t REPLICA IDENTITY {live};", $"CREATE TABLE public.t (a int); ALTER TABLE public.t REPLICA IDENTITY {project};"));

    [TestMethod]
    public void AReplicaIdentityStatedOnATableWithNoneStatedIsSet()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" REPLICA IDENTITY NOTHING;",
            Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int); ALTER TABLE public.t REPLICA IDENTITY NOTHING;"));

    [TestMethod]
    public void StorageParametersAreSetAndResetTogether()
    {
        Assert.AreEqual("ALTER TABLE \"public\".\"t\" SET (fillfactor = 70, autovacuum_enabled = false);", Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int) WITH (fillfactor = 70, autovacuum_enabled = false);"));
        Assert.AreEqual("ALTER TABLE \"public\".\"t\" RESET (fillfactor, autovacuum_enabled);", Alter("CREATE TABLE public.t (a int) WITH (fillfactor = 70, autovacuum_enabled = false);", "CREATE TABLE public.t (a int);"));
    }

    [TestMethod]
    public void RowLevelSecurityIsEnabledAndForcedThenDisabledAndNotForced()
    {
        const string on = "CREATE TABLE public.t (a int); ALTER TABLE public.t ENABLE ROW LEVEL SECURITY; ALTER TABLE public.t FORCE ROW LEVEL SECURITY;";

        Assert.AreEqual("ALTER TABLE \"public\".\"t\" ENABLE ROW LEVEL SECURITY;\nALTER TABLE \"public\".\"t\" FORCE ROW LEVEL SECURITY;", Alter("CREATE TABLE public.t (a int);", on));
        Assert.AreEqual("ALTER TABLE \"public\".\"t\" DISABLE ROW LEVEL SECURITY;\nALTER TABLE \"public\".\"t\" NO FORCE ROW LEVEL SECURITY;", Alter(on, "CREATE TABLE public.t (a int);"));
    }

    [TestMethod]
    public void AnAccessMethodLeftOutIsLeftAloneAndOneStatedIsSet()
    {
        Assert.AreEqual("COMMENT ON TABLE \"public\".\"t\" IS 'c';", Alter("CREATE TABLE public.t (a int) USING heap2;", "CREATE TABLE public.t (a int); COMMENT ON TABLE public.t IS 'c';"));
        Assert.AreEqual("ALTER TABLE \"public\".\"t\" SET ACCESS METHOD \"heap2\";", Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int) USING heap2;"));
    }

    [TestMethod]
    public void AnAddedColumnsStorageWrittenInItsDefinitionIsNotSetAgain()
        => Assert.AreEqual("ALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" text STORAGE main;", Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int, b text STORAGE MAIN);"));

    [TestMethod]
    public void AnAddedColumnsStorageSetByAlterAndCommentFollowIt()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" text;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" SET STORAGE main;\nCOMMENT ON COLUMN \"public\".\"t\".\"b\" IS 'x';",
            Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int, b text); ALTER TABLE public.t ALTER COLUMN b SET STORAGE MAIN; COMMENT ON COLUMN public.t.b IS 'x';"));

    [TestMethod]
    public void AnAddedColumnsNamedNotNullWithoutACommentHasNoComment()
        => Assert.AreEqual("ALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" text CONSTRAINT \"bnn\" NOT NULL;", Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int, b text CONSTRAINT bnn NOT NULL);"));

    [TestMethod]
    public void AnAddedColumnsNotNullCommentFollowsItsStorage()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" text CONSTRAINT \"bnn\" NOT NULL;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" SET STORAGE main;\n" + NotNullComment("bnn", "'n'"),
            Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int, b text CONSTRAINT bnn NOT NULL); COMMENT ON CONSTRAINT bnn ON public.t IS 'n'; ALTER TABLE public.t ALTER COLUMN b SET STORAGE MAIN;"));

    [TestMethod]
    public void AnAddedColumnMadeNotNullNotValidIsAddedThenConstrained()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" int;\nALTER TABLE \"public\".\"t\" ADD CONSTRAINT \"bnn\" NOT NULL \"b\" NOT VALID;",
            Alter("CREATE TABLE public.t (a int);", "CREATE TABLE public.t (a int, b int); ALTER TABLE public.t ADD CONSTRAINT bnn NOT NULL b NOT VALID;"));

    [TestMethod]
    public void AGeneratedColumnAddedAgainTakesItsCommentAndNotNull()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DROP COLUMN \"b\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" int NOT NULL GENERATED ALWAYS AS (a * 3) STORED;\nCOMMENT ON COLUMN \"public\".\"t\".\"b\" IS 'c';",
            Alter("CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED);", "CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 3) STORED NOT NULL); COMMENT ON COLUMN public.t.b IS 'c';"));

    [TestMethod]
    public void AGeneratedColumnAddedAgainWithANamedNotNullTakesItsComment()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DROP COLUMN \"b\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" int CONSTRAINT \"bnn\" NOT NULL GENERATED ALWAYS AS (a * 3) STORED;\n" + NotNullComment("bnn", "'n'"),
            Alter("CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED);", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL GENERATED ALWAYS AS (a * 3) STORED); COMMENT ON CONSTRAINT bnn ON public.t IS 'n';"));

    [TestMethod]
    public void AGeneratedColumnAddedAgainWithANamedNotNullAndNoCommentHasNoComment()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DROP COLUMN \"b\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" int CONSTRAINT \"bnn\" NOT NULL GENERATED ALWAYS AS (a * 3) STORED;",
            Alter("CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED);", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL GENERATED ALWAYS AS (a * 3) STORED);"));

    [TestMethod]
    public void AGeneratedColumnAddedAgainHasItsStorageSetAfterOrWritten()
    {
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DROP COLUMN \"b\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" int GENERATED ALWAYS AS (a * 3) STORED;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" SET STORAGE main;",
            Alter("CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED);", "CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 3) STORED); ALTER TABLE public.t ALTER COLUMN b SET STORAGE MAIN;"));
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DROP COLUMN \"b\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"b\" int STORAGE main GENERATED ALWAYS AS (a * 3) STORED;",
            Alter("CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED);", "CREATE TABLE public.t (a int, b int STORAGE MAIN GENERATED ALWAYS AS (a * 3) STORED);"));
    }

    [TestMethod]
    public void AnOrdinaryColumnMadeGeneratedIsLeftToTheUser()
        => Assert.AreEqual(
            "-- TODO: Column \"b\" of \"public\".\"t\" became a generated column. PostgreSQL cannot convert an existing column in place; drop and add it (its current values are lost).",
            Alter("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED);"));

    [TestMethod]
    public void AnOrdinaryColumnMadeGeneratedHasNothingElseChanged()
        => Assert.AreEqual(
            "-- TODO: Column \"b\" of \"public\".\"t\" became a generated column. PostgreSQL cannot convert an existing column in place; drop and add it (its current values are lost).",
            Alter("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b int GENERATED ALWAYS AS (a * 2) STORED); COMMENT ON COLUMN public.t.b IS 'c';"));

    [TestMethod]
    public void AVirtualColumnMadeOrdinaryIsMadeStoredFirstAndKeepsItsValues()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DROP COLUMN \"g\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 2) STORED;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;",
            Alter("CREATE TABLE public.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) VIRTUAL);", "CREATE TABLE public.t (id int, n int, g int);"));

    [TestMethod]
    public void AVirtualColumnMadeOrdinaryWithAnotherCommentTakesOnlyTheNewOne()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DROP COLUMN \"g\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"g\" int GENERATED ALWAYS AS (n * 2) STORED;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;\n"
                + "COMMENT ON COLUMN \"public\".\"t\".\"g\" IS 'd';",
            Alter("CREATE TABLE public.t (id int, n int, g int GENERATED ALWAYS AS (n * 2) VIRTUAL); COMMENT ON COLUMN public.t.g IS 'c';", "CREATE TABLE public.t (id int, n int, g int); COMMENT ON COLUMN public.t.g IS 'd';"));

    [TestMethod]
    public void AVirtualColumnMadeOrdinaryKeepsItsNotNullsComment()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DROP COLUMN \"g\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"g\" int CONSTRAINT \"gnn\" NOT NULL GENERATED ALWAYS AS (n * 2) STORED;\n"
                + NotNullComment("gnn", "'k'") + "\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;",
            Alter(
                "CREATE TABLE public.t (id int, n int, g int CONSTRAINT gnn NOT NULL GENERATED ALWAYS AS (n * 2) VIRTUAL); COMMENT ON CONSTRAINT gnn ON public.t IS 'k';",
                "CREATE TABLE public.t (id int, n int, g int CONSTRAINT gnn NOT NULL); COMMENT ON CONSTRAINT gnn ON public.t IS 'k';"));

    [TestMethod]
    [DataRow("CONSTRAINT gnn NOT NULL", "CONSTRAINT \"gnn\" NOT NULL")]
    [DataRow("NOT NULL", "NOT NULL")]
    public void AVirtualColumnMadeOrdinaryWithANotNullAndNoCommentHasNoComment(string notNull, string written)
        => Assert.AreEqual(
            $"ALTER TABLE \"public\".\"t\" DROP COLUMN \"g\";\nALTER TABLE \"public\".\"t\" ADD COLUMN \"g\" int {written} GENERATED ALWAYS AS (n * 2) STORED;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"g\" DROP EXPRESSION;",
            Alter($"CREATE TABLE public.t (id int, n int, g int {notNull} GENERATED ALWAYS AS (n * 2) VIRTUAL);", $"CREATE TABLE public.t (id int, n int, g int {notNull});"));

    [TestMethod]
    public void AnIdentityTakenAwayIsDroppedThenItsNotNull()
    {
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"id\" DROP IDENTITY;\nALTER TABLE \"public\".\"t\" ALTER COLUMN \"id\" DROP NOT NULL;",
            Alter("CREATE TABLE public.t (id int GENERATED ALWAYS AS IDENTITY);", "CREATE TABLE public.t (id int);"));
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"id\" DROP IDENTITY;",
            Alter("CREATE TABLE public.t (id int GENERATED ALWAYS AS IDENTITY);", "CREATE TABLE public.t (id int NOT NULL);"));
    }

    [TestMethod]
    public void APartitionKeysColumnRetypedIsLeftToTheUser()
        => Assert.AreEqual(
            "-- TODO: Column \"n\" of \"public\".\"p\" is in its partition key and changed its type. PostgreSQL cannot alter a column of a partition key; recreate the partitioned table.",
            Alter("CREATE TABLE public.p (n int) PARTITION BY LIST (n);", "CREATE TABLE public.p (n bigint) PARTITION BY LIST (n);"));

    [TestMethod]
    public void AnInheritingTablesOwnColumnIsDroppedOnIt()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"k\" DROP COLUMN \"y\";",
            Alter("CREATE TABLE public.q (id int); CREATE TABLE public.k (z int, y int) INHERITS (public.q);", "CREATE TABLE public.q (id int); CREATE TABLE public.k (z int) INHERITS (public.q);"));

    [TestMethod]
    public void AQuoteInANameIsDoubled()
        => Assert.AreEqual("ALTER TABLE \"public\".\"t\" DROP COLUMN \"x\"\"y\";", Alter("CREATE TABLE public.t (a int, \"x\"\"y\" int);", "CREATE TABLE public.t (a int);"));

    [TestMethod]
    public void ATypedTablesColumnRetypedWithItsTypeIsNotAlteredAgain()
    {
        var alters = Alters(Batch("CREATE TYPE public.ty AS (b int); CREATE TABLE public.t OF public.ty;", "CREATE TYPE public.ty AS (b bigint); CREATE TABLE public.t OF public.ty;"));

        CollectionAssert.AreEqual(
            new[] { "ALTER TYPE \"public\".\"ty\" ALTER ATTRIBUTE \"b\" TYPE bigint CASCADE;", "-- No column-level changes detected for table 'public.t'." },
            alters.ToArray(),
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void AChildsOwnGeneratedColumnIsChangedInPlaceOnIt()
        => Assert.AreEqual(
            SetExpression("id * 7"),
            Alter(
                "CREATE TABLE public.q (id int, w int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (w int GENERATED ALWAYS AS (id * 5) STORED) INHERITS (public.q);",
                "CREATE TABLE public.q (id int, w int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (w int GENERATED ALWAYS AS (id * 7) STORED) INHERITS (public.q);"));

    [TestMethod]
    public void AChildsOwnGeneratedColumnThatUsesAColumnAddedWithItIsChangedAfterTheAdd()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"k\" ADD COLUMN \"z\" int;\n" + SetExpression("z * 7"),
            Alter(
                "CREATE TABLE public.q (id int, w int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (w int GENERATED ALWAYS AS (id * 5) STORED) INHERITS (public.q);",
                "CREATE TABLE public.q (id int, w int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (w int GENERATED ALWAYS AS (z * 7) STORED, z int) INHERITS (public.q);"));

    private static string SetExpression(string expression)
        => "DO $hkmast$\nBEGIN\n    IF current_setting('server_version_num')::int < 170000 THEN\n"
            + "        RAISE EXCEPTION USING MESSAGE = 'The expression of generated column \"w\" of \"public\".\"k\" changes, and a table above it has the column too: only PostgreSQL 17 and later can change it.';\n"
            + $"    END IF;\n    EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"w\" SET EXPRESSION AS ({expression})';\nEND\n$hkmast$;";

    internal static string NotNullComment(string name, string comment)
        => $"DO $hkmast$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n        COMMENT ON CONSTRAINT \"{name}\" ON \"public\".\"t\" IS {comment};\n    END IF;\nEND\n$hkmast$;";
}

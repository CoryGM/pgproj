// G-459 (package P2)
using static PgProj.Deploy.Tests.P2DeploySupport;
using static PgProj.Deploy.Tests.TableInPlaceAlterDeployTests;

namespace PgProj.Deploy.Tests;

/// <summary>
/// A column's NOT NULL changed in place: set, dropped, made <c>NO INHERIT</c> or not, made valid or not valid, renamed, and its comment, each in the form
/// PostgreSQL has for it.
/// </summary>
[TestClass]
public sealed class NotNullAlterDeployTests
{
    private const string RenameToBnn = "DO $pgproj$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n"
        + "        EXECUTE format('ALTER TABLE %s RENAME CONSTRAINT %I TO %I', '\"public\".\"t\"'::regclass, (SELECT conname FROM pg_catalog.pg_constraint WHERE conrelid = '\"public\".\"t\"'::regclass AND contype = 'n' AND conkey = ARRAY[(SELECT attnum FROM pg_catalog.pg_attribute WHERE attrelid = '\"public\".\"t\"'::regclass AND attname = 'b')]::int2[]), 'bnn');\n"
        + "    END IF;\nEND\n$pgproj$;";

    [TestMethod]
    public void AColumnMadeNotNullUnderAnOwnNameIsRenamedOnAServerThatStoresIt()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" SET NOT NULL;\n" + RenameToBnn,
            Alter("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL);"));

    [TestMethod]
    public void AColumnMadeNotNullUnderPostgreSqlsOwnNameIsNotRenamed()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" SET NOT NULL;",
            Alter("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b int CONSTRAINT t_b_not_null NOT NULL);"));

    [TestMethod]
    public void AColumnMadeNotNullWithACommentIsRenamedThenCommented()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" SET NOT NULL;\n" + RenameToBnn + "\n" + NotNullComment("bnn", "'n'"),
            Alter("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL); COMMENT ON CONSTRAINT bnn ON public.t IS 'n';"));

    [TestMethod]
    public void AColumnMadeNotNullNotValidIsAddedUnderItsNameAndNotRenamed()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ADD CONSTRAINT \"bnn\" NOT NULL \"b\" NOT VALID;",
            Alter("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b int); ALTER TABLE public.t ADD CONSTRAINT bnn NOT NULL b NOT VALID;"));

    [TestMethod]
    public void ANotNullRenamedIsRenamed()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" RENAME CONSTRAINT \"old\" TO \"bnn\";",
            Alter("CREATE TABLE public.t (a int, b int CONSTRAINT old NOT NULL);", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL);"));

    [TestMethod]
    public void ANotNullsCommentIsSetAndCleared()
    {
        const string table = "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL);";

        Assert.AreEqual(NotNullComment("bnn", "'n'"), Alter(table, table + " COMMENT ON CONSTRAINT bnn ON public.t IS 'n';"));
        Assert.AreEqual(NotNullComment("bnn", "NULL"), Alter(table + " COMMENT ON CONSTRAINT bnn ON public.t IS 'n';", table + " COMMENT ON CONSTRAINT bnn ON public.t IS NULL;"));
    }

    [TestMethod]
    public void ANotNullsCommentTheProjectDoesNotStateIsLeftAlone()
        => Assert.AreEqual(
            "COMMENT ON TABLE \"public\".\"t\" IS 'x';",
            Alter("CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL); COMMENT ON CONSTRAINT bnn ON public.t IS 'n';", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL); COMMENT ON TABLE public.t IS 'x';"));

    [TestMethod]
    public void ANotNullMadeNoInheritIsAddedSoWhenTheColumnBecomesNotNull()
    {
        Assert.AreEqual("ALTER TABLE \"public\".\"t\" ADD NOT NULL \"b\" NO INHERIT;", Alter("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b int NOT NULL NO INHERIT);"));
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ADD CONSTRAINT \"bnn\" NOT NULL \"b\" NO INHERIT NOT VALID;",
            Alter("CREATE TABLE public.t (a int, b int);", "CREATE TABLE public.t (a int, b int); ALTER TABLE public.t ADD CONSTRAINT bnn NOT NULL b NO INHERIT NOT VALID;"));
    }

    [TestMethod]
    public void ANotNullsNoInheritIsToggledByItsName()
    {
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER CONSTRAINT \"bnn\" INHERIT;",
            Alter("CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL NO INHERIT);", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL);"));
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER CONSTRAINT \"bnn\" NO INHERIT;",
            Alter("CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL);", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL NO INHERIT);"));
    }

    [TestMethod]
    public void ANotNullsNoInheritWithoutAKnownNameIsLeftToTheUser()
        => Assert.AreEqual(
            "-- TODO: The NOT NULL of column \"b\" of \"public\".\"t\" became NO INHERIT, but its constraint's name is not known; run ALTER TABLE ... ALTER CONSTRAINT <name> NO INHERIT.",
            Alter("CREATE TABLE public.t (a int, b int NOT NULL);", "CREATE TABLE public.t (a int, b int NOT NULL NO INHERIT);"));

    [TestMethod]
    public void AValidNotNullMadeNotValidIsDroppedAndAddedBack()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" DROP NOT NULL;\nALTER TABLE \"public\".\"t\" ADD CONSTRAINT \"bnn\" NOT NULL \"b\" NOT VALID;",
            Alter("CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL);", "CREATE TABLE public.t (a int, b int); ALTER TABLE public.t ADD CONSTRAINT bnn NOT NULL b NOT VALID;"));

    [TestMethod]
    public void ANotValidNotNullMadeValidIsValidatedByName()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"bnn\";",
            Alter("CREATE TABLE public.t (a int, b int); ALTER TABLE public.t ADD CONSTRAINT bnn NOT NULL b NOT VALID;", "CREATE TABLE public.t (a int, b int CONSTRAINT bnn NOT NULL);"));

    [TestMethod]
    public void ATypedTablesColumnMadeNotNullWithACommentIsCommented()
    {
        const string type = "CREATE TYPE public.ty AS (b int, c text); ";

        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"b\" SET NOT NULL;\n" + RenameToBnn + "\n" + NotNullComment("bnn", "'n'"),
            Alter(type + "CREATE TABLE public.t OF public.ty;", type + "CREATE TABLE public.t OF public.ty (b WITH OPTIONS CONSTRAINT bnn NOT NULL); COMMENT ON CONSTRAINT bnn ON public.t IS 'n';"));
    }

    [TestMethod]
    public void ANotNullNoLongerNoInheritWithoutAKnownNameIsLeftToTheUser()
        => Assert.AreEqual(
            "-- TODO: The NOT NULL of column \"b\" of \"public\".\"t\" is no longer NO INHERIT, but its constraint's name is not known; run ALTER TABLE ... ALTER CONSTRAINT <name> INHERIT.",
            Alter("CREATE TABLE public.t (a int, b int NOT NULL NO INHERIT);", "CREATE TABLE public.t (a int, b int NOT NULL);"));

    [TestMethod]
    public void AFieldAddedToATypedTablesTypeAndMadeNotNullThereTakesItsComment()
    {
        var alters = Alters(Batch(
            "CREATE TYPE public.ty AS (b int); CREATE TABLE public.t OF public.ty;",
            "CREATE TYPE public.ty AS (b int, c text); CREATE TABLE public.t OF public.ty (c WITH OPTIONS CONSTRAINT cnn NOT NULL); COMMENT ON CONSTRAINT cnn ON public.t IS 'n';"));

        CollectionAssert.AreEqual(
            new[]
            {
                "ALTER TYPE \"public\".\"ty\" ADD ATTRIBUTE \"c\" text CASCADE;",
                "ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" SET NOT NULL;\n" + RenameToBnn.Replace("'b'", "'c'", StringComparison.Ordinal).Replace("'bnn'", "'cnn'", StringComparison.Ordinal) + "\n" + NotNullComment("cnn", "'n'"),
            },
            alters.ToArray(),
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void TheRenamesBelowAreLeftAloneWhenANamedNotNullIsCommented()
    {
        const string partition = " CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL, n int{0}); ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);";
        var alters = Alters(Batch(
            "CREATE TABLE public.p (id int NOT NULL, n int) PARTITION BY LIST (id);" + string.Format(System.Globalization.CultureInfo.InvariantCulture, partition, string.Empty),
            "CREATE TABLE public.p (id int NOT NULL, n int CONSTRAINT p_x NOT NULL) PARTITION BY LIST (id);" + string.Format(System.Globalization.CultureInfo.InvariantCulture, partition, " CONSTRAINT o_x NOT NULL")
                + " COMMENT ON CONSTRAINT p_x ON public.p IS 'k';"));

        CollectionAssert.AreEqual(
            new[]
            {
                "DO $pgproj$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n        EXECUTE 'ALTER TABLE \"public\".\"o\" ADD CONSTRAINT \"o_x\" NOT NULL \"n\"';\n"
                    + "        EXECUTE 'ALTER TABLE \"public\".\"p\" ADD CONSTRAINT \"p_x\" NOT NULL \"n\"';\n    ELSE\n        EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"n\" SET NOT NULL';\n    END IF;\nEND\n$pgproj$;\n"
                    + NotNullComment("p_x", "'k'").Replace("\"t\"", "\"p\"", StringComparison.Ordinal),
                "ALTER TABLE \"public\".\"o\" ALTER COLUMN \"n\" SET NOT NULL;",
            },
            alters.ToArray(),
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void AnUnnamedNotNullAboveAPartitionThatNamesItsOwnIsAddedUnnamedAfterIt()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.p (id int NOT NULL, n int) PARTITION BY LIST (id); CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL, n int); ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);",
            "CREATE TABLE public.p (id int NOT NULL, n int NOT NULL) PARTITION BY LIST (id); CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL, n int CONSTRAINT o_x NOT NULL); ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);"));

        CollectionAssert.AreEqual(
            new[]
            {
                "DO $pgproj$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n        EXECUTE 'ALTER TABLE \"public\".\"o\" ADD CONSTRAINT \"o_x\" NOT NULL \"n\"';\n"
                    + "        EXECUTE 'ALTER TABLE \"public\".\"p\" ADD NOT NULL \"n\"';\n    ELSE\n        EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"n\" SET NOT NULL';\n    END IF;\nEND\n$pgproj$;",
                "ALTER TABLE \"public\".\"o\" ALTER COLUMN \"n\" SET NOT NULL;",
            },
            alters.ToArray(),
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void ANamedIdentityColumnAddedAboveAPartitionThatNamesItsNotNullIsNamedAgainUnderItsOwnName()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.p (id int NOT NULL) PARTITION BY LIST (id); CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL); ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);",
            "CREATE TABLE public.p (id int NOT NULL, w int CONSTRAINT p_w NOT NULL GENERATED ALWAYS AS IDENTITY) PARTITION BY LIST (id); CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL, w int CONSTRAINT o_w NOT NULL); ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);"));

        Assert.AreEqual(
            "ALTER TABLE \"public\".\"p\" ADD COLUMN \"w\" int CONSTRAINT \"p_w\" NOT NULL GENERATED ALWAYS AS IDENTITY;\nDO $pgproj$\nDECLARE\n    reached bigint;\n    used boolean;\nBEGIN\n"
                + "    IF current_setting('server_version_num')::int < 180000 THEN\n        RETURN;\n    END IF;\n"
                + "    EXECUTE 'SELECT last_value, is_called FROM ' || pg_get_serial_sequence('\"public\".\"p\"', 'w') INTO reached, used;\n"
                + "    EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"w\" DROP IDENTITY';\n"
                + "    EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"w\" DROP NOT NULL';\n"
                + "    EXECUTE 'ALTER TABLE \"public\".\"o\" ADD CONSTRAINT \"o_w\" NOT NULL \"w\"';\n"
                + "    EXECUTE 'ALTER TABLE \"public\".\"p\" ADD CONSTRAINT \"p_w\" NOT NULL \"w\"';\n"
                + "    EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"w\" ADD GENERATED ALWAYS AS IDENTITY';\n"
                + "    PERFORM setval(pg_get_serial_sequence('\"public\".\"p\"', 'w')::regclass, reached, used);\nEND\n$pgproj$;",
            alters[0],
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void ATableMadeTypedOrNotIsConvertedWithOfAndNotOf()
    {
        const string type = "CREATE TYPE public.ty AS (b int, c text); ";

        Assert.AreEqual("ALTER TABLE \"public\".\"t\" NOT OF;", Alter(type + "CREATE TABLE public.t OF public.ty;", type + "CREATE TABLE public.t (b int, c text);"));
        Assert.AreEqual("ALTER TABLE \"public\".\"t\" OF \"public\".\"ty\";", Alter(type + "CREATE TABLE public.t (b int, c text);", type + "CREATE TABLE public.t OF public.ty;"));
    }
}

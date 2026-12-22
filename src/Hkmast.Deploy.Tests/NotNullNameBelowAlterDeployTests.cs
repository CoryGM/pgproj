// G-459 (package P2)
using static Hkmast.Deploy.Tests.P2DeploySupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-438's script for tables that inherit or are partitions (the Docker suite's <c>NotNullNameBelowEndToEndTests</c> runs it on a server): a NOT NULL that tables below
/// name themselves is added there first, an identity's is named there again, and a rename PostgreSQL cannot make is left to the user. Each table's alter, in order.
/// </summary>
[TestClass]
public sealed class NotNullNameBelowAlterDeployTests
{
    // o is attached with its own names; k is a child that lists the column.
    private const string Schema = """
        CREATE TABLE public.p (id int NOT NULL, n int P) PARTITION BY LIST (id);
        CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL, n int O);
        ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);
        CREATE TABLE public.q (id int, n int P);
        CREATE TABLE public.k (n int K) INHERITS (public.q);
        """;

    [TestMethod]
    public void AColumnAddedAboveTablesThatNameItsNotNullTakesTheirNamesFirst()
        => AssertAlters(
            new[]
            {
                "ALTER TABLE \"public\".\"k\" ADD COLUMN \"w\" int CONSTRAINT \"k_x\" NOT NULL DEFAULT 1;\nALTER TABLE \"public\".\"q\" ADD COLUMN \"w\" int CONSTRAINT \"p_x\" NOT NULL DEFAULT 1;",
                "-- No column-level changes detected for table 'public.k'.",
                "ALTER TABLE \"public\".\"p\" ADD COLUMN \"w\" int DEFAULT 1;\nDO $hkmast$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n        EXECUTE 'ALTER TABLE \"public\".\"o\" ADD CONSTRAINT \"o_x\" NOT NULL \"w\"';\n        EXECUTE 'ALTER TABLE \"public\".\"p\" ADD CONSTRAINT \"p_x\" NOT NULL \"w\"';\n    ELSE\n        EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"w\" SET NOT NULL';\n    END IF;\nEND\n$hkmast$;",
                "-- No column-level changes detected for table 'public.o'.",
            },
            Build(string.Empty, "p_x"),
            Build(", w int DEFAULT 1 @", "p_x"));

    [TestMethod]
    public void AColumnMadeNotNullAboveTablesThatNameItTakesTheirNamesFirst()
        => AssertAlters(
            new[]
            {
                "DO $hkmast$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n        EXECUTE 'ALTER TABLE \"public\".\"k\" ADD CONSTRAINT \"k_x\" NOT NULL \"n\"';\n        EXECUTE 'ALTER TABLE \"public\".\"q\" ADD CONSTRAINT \"p_x\" NOT NULL \"n\"';\n    ELSE\n        EXECUTE 'ALTER TABLE \"public\".\"q\" ALTER COLUMN \"n\" SET NOT NULL';\n    END IF;\nEND\n$hkmast$;",
                "ALTER TABLE \"public\".\"k\" ALTER COLUMN \"n\" SET NOT NULL;",
                "DO $hkmast$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n        EXECUTE 'ALTER TABLE \"public\".\"o\" ADD CONSTRAINT \"o_x\" NOT NULL \"n\"';\n        EXECUTE 'ALTER TABLE \"public\".\"p\" ADD CONSTRAINT \"p_x\" NOT NULL \"n\"';\n    ELSE\n        EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"n\" SET NOT NULL';\n    END IF;\nEND\n$hkmast$;",
                "ALTER TABLE \"public\".\"o\" ALTER COLUMN \"n\" SET NOT NULL;",
            },
            Build(string.Empty, "p_x"),
            Build("@", "p_x"));

    [TestMethod]
    public void AGeneratedColumnAddedAgainAboveTablesThatNameItsNotNullTakesTheirNamesFirst()
        => AssertAlters(
            new[]
            {
                "ALTER TABLE ONLY \"public\".\"q\" DROP COLUMN \"w\";\nALTER TABLE \"public\".\"k\" DROP COLUMN \"w\";\nALTER TABLE \"public\".\"k\" ADD COLUMN \"w\" int CONSTRAINT \"k_x\" NOT NULL GENERATED ALWAYS AS (id * 3) STORED;\nALTER TABLE \"public\".\"q\" ADD COLUMN \"w\" int CONSTRAINT \"p_x\" NOT NULL GENERATED ALWAYS AS (id * 3) STORED;",
                "-- No column-level changes detected for table 'public.k'.",
                "ALTER TABLE \"public\".\"p\" DROP COLUMN \"w\";\nALTER TABLE \"public\".\"p\" ADD COLUMN \"w\" int GENERATED ALWAYS AS (id * 3) STORED;\nDO $hkmast$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n        EXECUTE 'ALTER TABLE \"public\".\"o\" ADD CONSTRAINT \"o_x\" NOT NULL \"w\"';\n        EXECUTE 'ALTER TABLE \"public\".\"p\" ADD CONSTRAINT \"p_x\" NOT NULL \"w\"';\n    ELSE\n        EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"w\" SET NOT NULL';\n    END IF;\nEND\n$hkmast$;",
                "-- No column-level changes detected for table 'public.o'.",
            },
            Build(", w int GENERATED ALWAYS AS (id * 2) STORED @", "p_x"),
            Build(", w int GENERATED ALWAYS AS (id * 3) STORED @", "p_x"));

    [TestMethod]
    public void ARenameOfANotNullATableAboveOrBelowHasTooIsLeftToTheUser()
        => AssertAlters(
            new[]
            {
                "-- TODO: The NOT NULL constraint of column \"n\" of \"public\".\"q\" is named \"p_x\" in the database and \"p_y\" in the project. PostgreSQL cannot rename it: a table above has the constraint too, or one below has it under another name. State the database's name, or leave the name out.",
                "-- TODO: The NOT NULL constraint of column \"n\" of \"public\".\"p\" is named \"p_x\" in the database and \"p_y\" in the project. PostgreSQL cannot rename it: a table above has the constraint too, or one below has it under another name. State the database's name, or leave the name out.",
            },
            Build("@", "p_x"),
            Build("@", "p_y"));

    [TestMethod]
    public void AnIdentityColumnAddedAboveAPartitionThatNamesItsNotNullIsNamedThereAgain()
        => AssertAlters(
            new[]
            {
                "ALTER TABLE \"public\".\"p\" ADD COLUMN \"W w\" int NOT NULL GENERATED ALWAYS AS IDENTITY (START WITH 10 INCREMENT BY 5);\nDO $hkmast$\nDECLARE\n    reached bigint;\n    used boolean;\nBEGIN\n    IF current_setting('server_version_num')::int < 180000 THEN\n        RETURN;\n    END IF;\n    EXECUTE 'SELECT last_value, is_called FROM ' || pg_get_serial_sequence('\"public\".\"p\"', 'W w') INTO reached, used;\n    EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"W w\" DROP IDENTITY';\n    EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"W w\" DROP NOT NULL';\n    EXECUTE 'ALTER TABLE \"public\".\"o\" ADD CONSTRAINT \"o_w\" NOT NULL \"W w\"';\n    EXECUTE 'ALTER TABLE \"public\".\"p\" ADD NOT NULL \"W w\"';\n    EXECUTE 'ALTER TABLE \"public\".\"p\" ALTER COLUMN \"W w\" ADD GENERATED ALWAYS AS IDENTITY (START WITH 10 INCREMENT BY 5)';\n    PERFORM setval(pg_get_serial_sequence('\"public\".\"p\"', 'W w')::regclass, reached, used);\nEND\n$hkmast$;",
                "-- No column-level changes detected for table 'public.o'.",
            },
            IdentitySchema(string.Empty, string.Empty),
            IdentitySchema(", \"W w\" int GENERATED ALWAYS AS IDENTITY (START WITH 10 INCREMENT BY 5)", ", \"W w\" int CONSTRAINT o_w NOT NULL"));

    [TestMethod]
    public void AnIdentityColumnAddedAboveAPartitionThatDoesNotNameItsNotNullIsAddedAlone()
        => AssertAlters(
            new[]
            {
                "ALTER TABLE \"public\".\"p\" ADD COLUMN \"W w\" int NOT NULL GENERATED ALWAYS AS IDENTITY;",
                "-- No column-level changes detected for table 'public.o'.",
            },
            IdentitySchema(string.Empty, string.Empty),
            IdentitySchema(", \"W w\" int GENERATED ALWAYS AS IDENTITY", ", \"W w\" int NOT NULL"));

    [TestMethod]
    public void ARenameOfAPartitionsOwnNotNullIsLeftToTheUser()
        => AssertAlters(
            new[]
            {
                "-- TODO: The NOT NULL constraint of column \"n\" of \"public\".\"o\" is named \"o_x\" in the database and \"o_y\" in the project. PostgreSQL cannot rename it: a table above has the constraint too, or one below has it under another name. State the database's name, or leave the name out.",
            },
            Build("@", "p_x"),
            Build("@", "p_x").Replace("o_x", "o_y", StringComparison.Ordinal));

    private static void AssertAlters(string[] expected, string live, string project)
    {
        var alters = Alters(Batch(live, project));
        CollectionAssert.AreEqual(expected, alters.ToArray(), string.Join("\n---\n", alters));
    }

    private static string IdentitySchema(string parent, string partition)
        => $"CREATE TABLE public.p (id int NOT NULL{parent}) PARTITION BY LIST (id); CREATE TABLE public.o (id int CONSTRAINT o_id NOT NULL{partition}); ALTER TABLE public.p ATTACH PARTITION public.o FOR VALUES IN (1);";

    /// <summary>The schema with <paramref name="rest"/> after each table's n, its <c>@</c> that table's named NOT NULL.</summary>
    private static string Build(string rest, string parentName)
    {
        var sql = Schema;
        foreach (var (mark, name) in new[] { ("n int P", parentName), ("n int O", "o_x"), ("n int K", "k_x") })
        {
            // k has id from q, so its generated column is the parent's.
            var own = mark == "n int K" && rest.Contains("GENERATED", StringComparison.Ordinal) ? ", w int @" : rest;
            sql = sql.Replace(mark, "n int " + own.Replace("@", $"CONSTRAINT {name} NOT NULL", StringComparison.Ordinal), StringComparison.Ordinal);
        }

        return sql;
    }
}

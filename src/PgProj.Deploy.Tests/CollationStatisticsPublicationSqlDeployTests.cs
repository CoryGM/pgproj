// G-459 (package P1)
using PgProj.Diff;
using PgProj.Semantics;
using static PgProj.Deploy.Tests.CreateSqlSupport;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-459: the <c>CREATE COLLATION</c>, <c>CREATE STATISTICS</c>, <c>CREATE PUBLICATION</c> and <c>ALTER PUBLICATION</c> <c>publish</c> writes, found by mutation testing: a
/// copied collation's comment, a libc collation's categories, an ICU collation's rules, names without a schema, a publication's tables with and without a column list and
/// filter, and which of <c>SET (...)</c>, <c>SET TABLE</c>, <c>DROP TABLE</c> and <c>DROP TABLES IN SCHEMA</c> a changed publication gets.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CollationStatisticsPublicationSqlDeployTests
{
    private const string PublicationTables = "CREATE SCHEMA s1; CREATE TABLE public.t (a int PRIMARY KEY, b int); CREATE TABLE public.u (a int PRIMARY KEY);\n";

    [TestMethod]
    public void ACopiedCollationIsWrittenAsACopyWithItsComment()
    {
        const string sql = "CREATE COLLATION public.c1 FROM \"C\";\nCOMMENT ON COLLATION public.c1 IS 'cc';";

        Assert.AreEqual("CREATE COLLATION \"public\".\"c1\" FROM \"C\";\nCOMMENT ON COLLATION \"public\".\"c1\" IS 'cc';", CreateSql(sql, "collation:public.c1"));
    }

    [TestMethod]
    public void ALibcCollationIsWrittenWithItsCategoriesAndNoLocale()
    {
        const string sql = "CREATE COLLATION public.c2 (provider = libc, lc_collate = 'C', lc_ctype = 'POSIX');";

        Assert.AreEqual("CREATE COLLATION \"public\".\"c2\" (\n    PROVIDER = libc,\n    LC_COLLATE = 'C',\n    LC_CTYPE = 'POSIX'\n);", CreateSql(sql, "collation:public.c2"));
    }

    [TestMethod]
    public void AnIcuCollationsRulesAndNondeterminismAreWritten()
    {
        const string sql = "CREATE COLLATION public.c4 (provider = icu, locale = 'und', rules = '&a < b', deterministic = false);";

        Assert.AreEqual(
            "CREATE COLLATION \"public\".\"c4\" (\n    PROVIDER = icu,\n    LOCALE = 'und',\n    DETERMINISTIC = false,\n    RULES = '&a < b'\n);",
            CreateSql(sql, "collation:public.c4"));
    }

    [TestMethod]
    public void ACollationOrStatisticsWithoutASchemaIsNamedAlone()
    {
        var model = Build("CREATE COLLATION public.c1 FROM \"C\";\nCREATE TABLE public.t (a int, b int);\nCREATE STATISTICS public.st ON a, b FROM public.t;");

        Assert.AreEqual("CREATE COLLATION \"c1\" FROM \"C\";", Generate(model.Collations.Values.Single() with { SchemaName = null }, ChangeNodeKind.Collation));
        Assert.AreEqual(
            "CREATE STATISTICS \"st\" ON \"a\", \"b\" FROM \"t\";",
            Generate(model.Statistics.Values.Single() with { SchemaName = null, TableSchemaName = null }, ChangeNodeKind.Statistics));
    }

    [TestMethod]
    public void StatisticsAreWrittenWithTheirKindsElementsAndTableAndACommentOnlyWhenTheyHaveOne()
    {
        const string sql = """
            CREATE TABLE public.t (a int, b int);
            CREATE STATISTICS public.st ON a, b FROM public.t;
            CREATE STATISTICS st2 (ndistinct) ON a, (a + b) FROM t;
            COMMENT ON STATISTICS public.st IS 'sc';
            """;

        Assert.AreEqual("CREATE STATISTICS \"public\".\"st\" ON \"a\", \"b\" FROM \"public\".\"t\";\nCOMMENT ON STATISTICS \"public\".\"st\" IS 'sc';", CreateSql(sql, "statistics:public.st"));
        Assert.AreEqual("CREATE STATISTICS \"public\".\"st2\" (ndistinct) ON \"a\", (a + b) FROM \"public\".\"t\";", CreateSql(sql, "statistics:public.st2"));
    }

    [TestMethod]
    public void APublicationsTablesAreWrittenWithAColumnListAndFilterOnlyWhenTheyHaveThem()
    {
        const string sql = PublicationTables
            + "CREATE PUBLICATION p FOR TABLE public.t (a, b) WHERE (a > 0), public.u, TABLES IN SCHEMA s1 WITH (publish = 'insert, update', publish_via_partition_root = true);";

        Assert.AreEqual(
            "CREATE PUBLICATION \"p\"\n    FOR TABLE \"public\".\"t\" (\"a\", \"b\") WHERE (a > 0), \"public\".\"u\", TABLES IN SCHEMA \"s1\"\n    WITH (publish = 'insert, update', publish_via_partition_root = true);",
            CreateSql(sql, "publication:p"));
    }

    [TestMethod]
    public void APublicationWhoseTablesChangeIsSetToItsNewTablesAndNothingElse()
    {
        Assert.AreEqual(
            "ALTER PUBLICATION \"p\" SET TABLE \"public\".\"t\", \"public\".\"u\";",
            AlterSql("CREATE PUBLICATION p FOR TABLE public.t;", "CREATE PUBLICATION p FOR TABLE public.t, public.u;"));
    }

    [TestMethod]
    public void APublicationWhoseOptionChangesIsSetToEveryOptionAndNothingElse()
    {
        Assert.AreEqual(
            "ALTER PUBLICATION \"p\" SET (publish = 'update', publish_via_partition_root = false);",
            AlterSql("CREATE PUBLICATION p FOR TABLE public.t WITH (publish = 'insert');", "CREATE PUBLICATION p FOR TABLE public.t WITH (publish = 'update');"));
    }

    [TestMethod]
    public void APublishGeneratedColumnsOptionThatWentAwayIsSetBackToNone()
    {
        Assert.AreEqual(
            "ALTER PUBLICATION \"p\" SET (publish = 'insert, update, delete, truncate', publish_via_partition_root = false, publish_generated_columns = none);",
            AlterSql("CREATE PUBLICATION p FOR TABLE public.t WITH (publish_generated_columns = stored);", "CREATE PUBLICATION p FOR TABLE public.t;"));
        Assert.AreEqual(
            "ALTER PUBLICATION \"p\" SET (publish = 'insert, update, delete, truncate', publish_via_partition_root = false, publish_generated_columns = stored);",
            AlterSql("CREATE PUBLICATION p FOR TABLE public.t;", "CREATE PUBLICATION p FOR TABLE public.t WITH (publish_generated_columns = stored);"));
    }

    [TestMethod]
    public void APublicationMovedFromTablesToASchemaWithAnOptionChangedGetsBothStatements()
    {
        Assert.AreEqual(
            "ALTER PUBLICATION \"p\" SET (publish = 'insert', publish_via_partition_root = false);\nALTER PUBLICATION \"p\" SET TABLES IN SCHEMA \"s1\";",
            AlterSql("CREATE PUBLICATION p FOR TABLE public.t;", "CREATE PUBLICATION p FOR TABLES IN SCHEMA s1 WITH (publish = 'insert');"));
    }

    [TestMethod]
    public void APublicationThatNamesNothingAnyMoreDropsWhatItNamed()
    {
        Assert.AreEqual("ALTER PUBLICATION \"p\" DROP TABLES IN SCHEMA \"s1\";", AlterSql("CREATE PUBLICATION p FOR TABLES IN SCHEMA s1;", "CREATE PUBLICATION p;"));
        Assert.AreEqual("ALTER PUBLICATION \"p\" DROP TABLE \"public\".\"t\";", AlterSql("CREATE PUBLICATION p FOR TABLE public.t;", "CREATE PUBLICATION p;"));
        Assert.AreEqual(
            "ALTER PUBLICATION \"p\" DROP TABLE \"public\".\"t\";\nALTER PUBLICATION \"p\" DROP TABLES IN SCHEMA \"s1\";",
            AlterSql("CREATE PUBLICATION p FOR TABLE public.t, TABLES IN SCHEMA s1;", "CREATE PUBLICATION p;"));
    }

    private static string AlterSql(string oldPublication, string newPublication)
        => OperationSql(Publish(Build(PublicationTables + oldPublication), Build(PublicationTables + newPublication)), "publication:p");

    [TestMethod]
    public void ALibcCollationStatedByItsLocaleIsWrittenWithIt()
    {
        // As a model made in code states it; the project's LOCALE is read as its two categories.
        var collation = Build("CREATE COLLATION public.c5 (provider = libc, locale = 'C');").Collations.Values.Single() with { Locale = "C", LcCollate = null, LcCtype = null };

        Assert.AreEqual("CREATE COLLATION \"public\".\"c5\" (\n    PROVIDER = libc,\n    LOCALE = 'C'\n);", Generate(collation, ChangeNodeKind.Collation));
    }

    [TestMethod]
    public void APublicationThatNamedSeveralSchemasDropsThemAll()
    {
        const string schemas = "CREATE SCHEMA s2;\n";

        Assert.AreEqual(
            "ALTER PUBLICATION \"p\" DROP TABLES IN SCHEMA \"s1\", \"s2\";",
            OperationSql(Publish(Build(PublicationTables + schemas + "CREATE PUBLICATION p FOR TABLES IN SCHEMA s1, s2;"), Build(PublicationTables + schemas + "CREATE PUBLICATION p;")), "publication:p"));
    }
}

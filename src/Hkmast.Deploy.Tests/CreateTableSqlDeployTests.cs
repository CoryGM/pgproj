// G-459 (package P1)
using Hkmast.Diff;
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.CreateSqlSupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-459: the <c>CREATE TABLE</c> <c>publish</c> writes, found by mutation testing: a foreign table's server and options, a partition made with its own columns and attached,
/// a typed table's <c>WITH OPTIONS</c>, <c>LIKE</c> clauses where they were written, a child's own <c>NOT NULL</c> on an inherited column, an empty table, the statements
/// that follow the table and how they are joined, and the states of a trigger or rule created on it.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CreateTableSqlDeployTests
{
    private const string TriggerFunction = "CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$;\n";

    [TestMethod]
    public void ATriggerOrRuleStatedEnabledIsCreatedWithNoStatementOfItsState()
    {
        const string sql = "CREATE TABLE public.t (id int);\n" + TriggerFunction
            + "CREATE TRIGGER tr AFTER INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();\nALTER TABLE public.t ENABLE TRIGGER tr;\n"
            + "CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTIFY t;\nALTER TABLE public.t ENABLE RULE r;";

        Assert.AreEqual("CREATE TRIGGER tr AFTER INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();", CreateSql(sql, "trigger:public.t.tr"));
        Assert.AreEqual("CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTIFY t;", CreateSql(sql, "rule:public.t.r"));
    }

    [TestMethod]
    public void ADisabledTriggerOrRuleIsDisabledRightAfterItIsCreated()
    {
        const string sql = "CREATE TABLE public.t (id int);\n" + TriggerFunction
            + "CREATE TRIGGER tr AFTER INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();\nALTER TABLE public.t DISABLE TRIGGER tr;\n"
            + "CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTIFY t;\nALTER TABLE public.t ENABLE REPLICA RULE r;";

        Assert.AreEqual(
            "CREATE TRIGGER tr AFTER INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f();\nALTER TABLE \"public\".\"t\" DISABLE TRIGGER \"tr\";",
            CreateSql(sql, "trigger:public.t.tr"));
        Assert.AreEqual(
            "CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTIFY t;\nALTER TABLE \"public\".\"t\" ENABLE REPLICA RULE \"r\";",
            CreateSql(sql, "rule:public.t.r"));
    }

    [TestMethod]
    public void ATriggersCopyDisabledOnAPartitionIsDisabledThereOnALineOfItsOwn()
    {
        const string sql = "CREATE TABLE public.p (id int) PARTITION BY LIST (id);\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);\n" + TriggerFunction
            + "CREATE TRIGGER tr AFTER INSERT ON public.p FOR EACH ROW EXECUTE FUNCTION public.f();\nALTER TABLE public.c DISABLE TRIGGER tr;";

        Assert.AreEqual(
            "CREATE TRIGGER tr AFTER INSERT ON public.p FOR EACH ROW EXECUTE FUNCTION public.f();\nALTER TABLE \"public\".\"c\" DISABLE TRIGGER \"tr\";",
            CreateSql(sql, "trigger:public.p.tr"));
    }

    [TestMethod]
    public void AForeignTableIsWrittenWithItsServerAndItsOptionsOnlyWhenItHasSome()
    {
        const string sql = """
            CREATE SERVER s FOREIGN DATA WRAPPER fdw;
            CREATE FOREIGN TABLE public.ft (a int OPTIONS (column_name 'x', "Other" 'y')) SERVER s OPTIONS (table_name 'x', "Schema" 'y');
            CREATE FOREIGN TABLE public.ft2 (a int) SERVER s;
            """;

        Assert.AreEqual(
            "CREATE FOREIGN TABLE \"public\".\"ft\" (\n    \"a\" int OPTIONS (column_name 'x', \"Other\" 'y')\n)\nSERVER \"s\" OPTIONS (table_name 'x', \"Schema\" 'y');\n" + Note,
            CreateSql(sql, "public.ft"));
        Assert.AreEqual("CREATE FOREIGN TABLE \"public\".\"ft2\" (\n    \"a\" int\n)\nSERVER \"s\";\n" + Note, CreateSql(sql, "public.ft2"));
    }

    [TestMethod]
    public void APartitionWhoseNotNullIsNamedOtherwiseIsMadeWithItsColumnsThenAttached()
    {
        const string sql = """
            CREATE TABLE public.p (id int NOT NULL, v text) PARTITION BY RANGE (id);
            CREATE TABLE public.c (id int CONSTRAINT c_nn NOT NULL, v text);
            ALTER TABLE public.p ATTACH PARTITION public.c FOR VALUES FROM (1) TO (10);
            """;

        Assert.AreEqual(
            "CREATE TABLE \"public\".\"c\" (\n    \"id\" int CONSTRAINT \"c_nn\" NOT NULL,\n    \"v\" text\n);\n"
                + "ALTER TABLE \"public\".\"p\" ATTACH PARTITION \"public\".\"c\" FOR VALUES FROM (1) TO (10);\n" + Note,
            CreateSql(sql, "public.c"));
    }

    [TestMethod]
    public void APartitionIsWrittenAsAPartitionOfItsParent()
    {
        const string sql = "CREATE TABLE public.p (id int, v text) PARTITION BY RANGE (id);\nCREATE TABLE public.c PARTITION OF public.p FOR VALUES FROM (1) TO (10);";

        Assert.AreEqual("CREATE TABLE \"public\".\"c\" PARTITION OF \"public\".\"p\" FOR VALUES FROM (1) TO (10);\n" + Note, CreateSql(sql, "public.c"));
    }

    [TestMethod]
    public void ATypedTableListsTheColumnsItGivesSomethingAsWithOptions()
    {
        const string sql = """
            CREATE TYPE public.ct AS (a int, b int, c text, d int);
            CREATE TABLE public.tt OF public.ct (a WITH OPTIONS GENERATED ALWAYS AS (b * 2) STORED, b WITH OPTIONS GENERATED ALWAYS AS IDENTITY (START WITH 5), c WITH OPTIONS DEFAULT 'x', d WITH OPTIONS NOT NULL);
            CREATE TABLE public.tt2 OF public.ct;
            """;

        Assert.AreEqual(
            "CREATE TABLE \"public\".\"tt\" OF \"public\".\"ct\" (\n"
                + "    \"a\" WITH OPTIONS GENERATED ALWAYS AS (b * 2) STORED,\n"
                + "    \"b\" WITH OPTIONS NOT NULL GENERATED ALWAYS AS IDENTITY (START WITH 5),\n"
                + "    \"c\" WITH OPTIONS DEFAULT 'x',\n"
                + "    \"d\" WITH OPTIONS NOT NULL\n);\n" + Note,
            CreateSql(sql, "public.tt"));
        Assert.AreEqual("CREATE TABLE \"public\".\"tt2\" OF \"public\".\"ct\";\n" + Note, CreateSql(sql, "public.tt2"));
    }

    [TestMethod]
    public void ATypedTablesVirtualGeneratedColumnIsWrittenVirtual()
    {
        const string sql = "CREATE TYPE public.ct AS (a int, b int);\nCREATE TABLE public.tt OF public.ct (a WITH OPTIONS GENERATED ALWAYS AS (b * 2) VIRTUAL);";

        Assert.AreEqual("CREATE TABLE \"public\".\"tt\" OF \"public\".\"ct\" (\n    \"a\" WITH OPTIONS GENERATED ALWAYS AS (b * 2) VIRTUAL\n);\n" + Note, CreateSql(sql, "public.tt"));
    }

    [TestMethod]
    public void ATypedTablesGeneratedColumnWithoutItsExpressionIsNotListed()
    {
        // A generated column whose expression is not known (a model made in code) gives the table nothing to write for it.
        var table = Build("CREATE TYPE public.ct AS (a int, b int);\nCREATE TABLE public.tt OF public.ct (a WITH OPTIONS GENERATED ALWAYS AS (b * 2) STORED);").Tables["public.tt"];
        var columns = table.Columns.Select(static column => column.Name == "a" ? column with { GeneratedExpression = null } : column).ToList();

        Assert.AreEqual("CREATE TABLE \"public\".\"tt\" OF \"public\".\"ct\";\n" + Note, Generate(table with { Columns = columns }, ChangeNodeKind.Table));
    }

    [TestMethod]
    public void LikeClausesAreWrittenWhereTheyWereWrittenTheLastOneAfterEveryColumn()
    {
        const string sql = "CREATE TABLE public.src (x int);\nCREATE TABLE public.t (LIKE public.src, a int, b int, LIKE public.src INCLUDING ALL);";

        var created = CreateSql(sql, "public.t");

        Assert.AreEqual("CREATE TABLE \"public\".\"t\" (\n    LIKE public.src,\n    \"a\" int,\n    \"b\" int,\n    LIKE public.src INCLUDING ALL\n);\n" + Note, created);
    }

    [TestMethod]
    public void AChildsOwnNotNullOnAnInheritedColumnIsAnElementNamedOnlyWhenItHasAName()
    {
        const string sql = """
            CREATE TABLE public.par (a int, b int, c int);
            CREATE TABLE public.ch (CONSTRAINT ch_a_nn NOT NULL a, NOT NULL b, NOT NULL c NO INHERIT) INHERITS (public.par);
            """;

        Assert.AreEqual(
            "CREATE TABLE \"public\".\"ch\" (\n    CONSTRAINT \"ch_a_nn\" NOT NULL \"a\",\n    NOT NULL \"b\",\n    NOT NULL \"c\" NO INHERIT\n)\nINHERITS (\"public\".\"par\");\n" + Note,
            CreateSql(sql, "public.ch"));
    }

    [TestMethod]
    public void ATableWithNoColumnsSaysSoUnlessItInheritsThem()
    {
        const string sql = "CREATE TABLE public.par (a int);\nCREATE TABLE public.ch () INHERITS (public.par);\nCREATE TABLE public.e ();";

        Assert.AreEqual("CREATE TABLE \"public\".\"e\" (\n    -- NOTE: This table declares no columns.\n);\n" + Note, CreateSql(sql, "public.e"));
        Assert.AreEqual("CREATE TABLE \"public\".\"ch\" (\n\n)\nINHERITS (\"public\".\"par\");\n" + Note, CreateSql(sql, "public.ch"));
    }

    [TestMethod]
    public void APartitionsDefaultInItsElementListIsNotSetAgainButOneSetByAlterTableIs()
    {
        const string sql = """
            CREATE TABLE public.p (id int, a int DEFAULT 1, b int DEFAULT 2) PARTITION BY LIST (id);
            CREATE TABLE public.c PARTITION OF public.p (a DEFAULT 5) FOR VALUES IN (1);
            ALTER TABLE ONLY public.c ALTER COLUMN b SET DEFAULT 7;
            """;

        Assert.AreEqual(
            "CREATE TABLE \"public\".\"c\" PARTITION OF \"public\".\"p\" (a DEFAULT 5) FOR VALUES IN (1);\n" + Note + "\n"
                + "ALTER TABLE ONLY \"public\".\"c\" ALTER COLUMN \"b\" SET DEFAULT 7;",
            CreateSql(sql, "public.c"));
    }

    [TestMethod]
    public void ANotValidNotNullIsAddedAfterAPlainTableAndAfterAPartition()
    {
        const string plain = "CREATE TABLE public.t (a int);\nALTER TABLE public.t ADD CONSTRAINT a_nn NOT NULL a NOT VALID;";
        const string partition = """
            CREATE TABLE public.p (id int, a int) PARTITION BY LIST (id);
            CREATE TABLE public.c PARTITION OF public.p FOR VALUES IN (1);
            ALTER TABLE public.c ADD CONSTRAINT a_nn NOT NULL a NOT VALID;
            """;

        Assert.AreEqual("CREATE TABLE \"public\".\"t\" (\n    \"a\" int\n);\n" + Note + "\nALTER TABLE \"public\".\"t\" ADD CONSTRAINT \"a_nn\" NOT NULL \"a\" NOT VALID;", CreateSql(plain, "public.t"));
        // A partition's is its own, on a column it takes from its parent (G-467).
        Assert.EndsWith("ALTER TABLE \"public\".\"c\" ADD CONSTRAINT \"a_nn\" NOT NULL \"a\" NOT VALID;", CreateSql(partition, "public.c"));
    }

    [TestMethod]
    public void ANamedNotNullIsCommentedOnlyWhenItHasAComment()
    {
        const string sql = "CREATE TABLE public.t (a int CONSTRAINT a_nn NOT NULL, b int CONSTRAINT b_nn NOT NULL);\nCOMMENT ON CONSTRAINT b_nn ON public.t IS 'bn';";

        var created = CreateSql(sql, "public.t");

        Assert.Contains("COMMENT ON CONSTRAINT \"b_nn\"", created);
        Assert.DoesNotContain("\"a_nn\" ON", created);
    }

    [TestMethod]
    public void TheStatementsAfterATableAreEachOnALineOfTheirOwnAndATableWithNoneEndsWithItsNote()
    {
        const string sql = "CREATE TABLE public.t (a int);\nALTER TABLE public.t ENABLE ROW LEVEL SECURITY;\nALTER TABLE public.t FORCE ROW LEVEL SECURITY;\nCREATE TABLE public.u (a int);";

        Assert.AreEqual(
            "CREATE TABLE \"public\".\"t\" (\n    \"a\" int\n);\n" + Note + "\nALTER TABLE \"public\".\"t\" ENABLE ROW LEVEL SECURITY;\nALTER TABLE \"public\".\"t\" FORCE ROW LEVEL SECURITY;",
            CreateSql(sql, "public.t"));
        Assert.AreEqual("CREATE TABLE \"public\".\"u\" (\n    \"a\" int\n);\n" + Note, CreateSql(sql, "public.u"));
    }

    [TestMethod]
    public void ATableWithoutASchemaIsNamedAlone()
    {
        var table = Build("CREATE TABLE public.t (a int);").Tables["public.t"];

        Assert.AreEqual("CREATE TABLE \"t\" (\n    \"a\" int\n);\n" + Note, Generate(table with { SchemaName = null }, ChangeNodeKind.Table));
    }
}

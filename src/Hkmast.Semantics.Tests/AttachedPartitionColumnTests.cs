using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-477: a partition made first and attached must have its parent's columns, as PostgreSQL requires: no column the parent lacks (<c>table "r1" contains column "z"
/// not found in parent "r"</c>), none missing (<c>child table is missing column "b"</c>), each of the same type and collation, NOT NULL where the parent's is,
/// generated where the parent's is and of the same kind, and none an identity. Each built without a word, and the partition was deployed with its parent's columns.
/// </summary>
[TestClass]
public sealed class AttachedPartitionColumnTests
{
    private const string Parent = "CREATE TABLE public.r (a int NOT NULL, b text COLLATE \"C\", c varchar(5), g int GENERATED ALWAYS AS (a * 2) STORED) PARTITION BY LIST (a);\n";

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], ["public"]);

    private static string[] Errors(DatabaseModel model)
        => [.. model.Diagnostics.Where(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error).Select(static diagnostic => diagnostic.Message)];

    private static DatabaseModel Attach(string partition)
        => Build(Parent + partition + "\nALTER TABLE public.r ATTACH PARTITION public.r1 FOR VALUES IN (1);");

    [TestMethod]
    public void TheIssuesPartitionWithAnExtraColumnIsRefused()
    {
        var model = Build("""
            CREATE TABLE public.r (a int) PARTITION BY LIST (a);
            CREATE TABLE public.r1 (a int, z int CONSTRAINT zn NOT NULL);
            ALTER TABLE public.r ATTACH PARTITION public.r1 FOR VALUES IN (1);
            """);

        CollectionAssert.AreEqual(new[] { "Partition public.r1 of public.r: column z is not a column of public.r; a partition may have only its parent's columns." }, Errors(model));
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.r1 (a int NOT NULL, b text COLLATE \"C\", g int GENERATED ALWAYS AS (a * 2) STORED);", "it lacks column c of public.r; a partition must have all its parent's columns")]
    [DataRow("CREATE TABLE public.r1 (a int NOT NULL, b text COLLATE \"C\", c varchar(6), g int GENERATED ALWAYS AS (a * 2) STORED);", "column c has a different type from public.r's")]
    [DataRow("CREATE TABLE public.r1 (a int NOT NULL, b text COLLATE \"C\", c varchar, g int GENERATED ALWAYS AS (a * 2) STORED);", "column c has a different type from public.r's")]
    [DataRow("CREATE TABLE public.r1 (a int NOT NULL, b text COLLATE \"C\", c varchar(5)[], g int GENERATED ALWAYS AS (a * 2) STORED);", "column c has a different type from public.r's")]
    [DataRow("CREATE TABLE public.r1 (a bigint NOT NULL, b text COLLATE \"C\", c varchar(5), g int GENERATED ALWAYS AS (a * 2) STORED);", "column a has a different type from public.r's")]
    [DataRow("CREATE TABLE public.r1 (a int NOT NULL, b text, c varchar(5), g int GENERATED ALWAYS AS (a * 2) STORED);", "column b has a different collation from public.r's")]
    [DataRow("CREATE TABLE public.r1 (a int, b text COLLATE \"C\", c varchar(5), g int GENERATED ALWAYS AS (a * 2) STORED);", "column a must be NOT NULL, as public.r's is")]
    [DataRow("CREATE TABLE public.r1 (a int NOT NULL, b text COLLATE \"C\", c varchar(5), g int);", "column g must be a generated column, as public.r's is")]
    [DataRow("CREATE TABLE public.r1 (a int NOT NULL, b text COLLATE \"C\", c varchar(5), g int GENERATED ALWAYS AS (a * 2) VIRTUAL);", "column g is VIRTUAL, but public.r's is STORED")]
    [DataRow("CREATE TABLE public.r1 (a int GENERATED ALWAYS AS IDENTITY, b text COLLATE \"C\", c varchar(5), g int GENERATED ALWAYS AS (a * 2) STORED);", "column a is an identity column, which a partition that is attached may not have")]
    public void APartitionUnlikeItsParentIsRefused(string partition, string reason)
        => CollectionAssert.AreEqual(new[] { $"Partition public.r1 of public.r: {reason}." }, Errors(Attach(partition)));

    [TestMethod]
    public void AGeneratedColumnWhereTheParentHasNoneIsRefused()
        => CollectionAssert.AreEqual(
            new[] { "Partition public.r1 of public.p: column b must not be a generated column, as public.p's is not." },
            Errors(Build("CREATE TABLE public.p (a int, b int) PARTITION BY LIST (a); CREATE TABLE public.r1 (a int, b int GENERATED ALWAYS AS (a * 2) STORED); ALTER TABLE public.p ATTACH PARTITION public.r1 FOR VALUES IN (1);")));

    [TestMethod]
    [DataRow("CREATE TABLE public.r1 (a int NOT NULL, b text COLLATE \"C\", c varchar(5), g int GENERATED ALWAYS AS (a * 2) STORED);")]
    [DataRow("CREATE TABLE public.r1 (g int GENERATED ALWAYS AS (a * 3) STORED, c character varying(5), b text COLLATE pg_catalog.\"C\", a int4 NOT NULL DEFAULT 0);")]
    [DataRow("CREATE TABLE public.r1 (LIKE public.r INCLUDING GENERATED);")]
    public void APartitionWithItsParentsColumnsIsAccepted(string partition)
    {
        var model = Attach(partition);

        Assert.IsEmpty(Errors(model), string.Join(" | ", Errors(model)));
        Assert.HasCount(4, model.Tables["public.r1"].Columns);
    }

    [TestMethod]
    [DataRow("text", "text COLLATE \"default\"")]
    [DataRow("text COLLATE \"C\"", "text COLLATE \"C\"")]
    [DataRow("numeric(5,2)", "decimal(5,2)")]
    [DataRow("timestamptz", "timestamp with time zone")]
    [DataRow("int[]", "integer[][]")]
    public void TheSameTypeOrCollationSpelledAnotherWayIsAccepted(string parentType, string partitionType)
    {
        var model = Build($"CREATE TABLE public.p (a int, b {parentType}) PARTITION BY LIST (a); CREATE TABLE public.r1 (a int, b {partitionType}); ALTER TABLE public.p ATTACH PARTITION public.r1 FOR VALUES IN (1);");

        Assert.IsEmpty(Errors(model), string.Join(" | ", Errors(model)));
    }

    [TestMethod]
    public void APartitionMadeWithPartitionOfIsNotChecked()
        => Assert.IsEmpty(Errors(Build(Parent + "CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);")));

    /// <summary>
    /// PostgreSQL adds a column the parent gets by <c>ALTER TABLE ... ADD COLUMN</c> to the partitions attached before it, and the project's files have no order
    /// between them: the partition is not refused, and gets the column, so one created with its own columns (here, in an order of its own) is deployed with it.
    /// </summary>
    [TestMethod]
    public void AColumnTheParentGetsByAlterIsAddedToThePartition()
    {
        var model = Build("""
            CREATE TABLE public.s (a int, b text) PARTITION BY LIST (a);
            CREATE TABLE public.s1 (b text, a int);
            ALTER TABLE public.s ATTACH PARTITION public.s1 FOR VALUES IN (1);
            ALTER TABLE public.s ADD COLUMN d int;
            """);

        Assert.IsEmpty(Errors(model), string.Join(" | ", Errors(model)));
        var partition = model.Tables["public.s1"];
        CollectionAssert.AreEqual(new[] { "b", "a", "d" }, partition.Columns.Select(static column => column.Name).ToArray());
        Assert.AreEqual("public.s1.d", partition.Columns[2].Key);
        Assert.IsTrue(partition.PartitionKeepsOwnColumns);
    }

    /// <summary>
    /// The same for a NOT NULL constraint of the parent's own, which PostgreSQL adds to the partitions attached before it under the parent's name: the partition is
    /// not refused, and has it (the deploy writes the parent's constraint in its <c>CREATE TABLE</c>, before the attach).
    /// </summary>
    [TestMethod]
    [DataRow("ALTER TABLE public.s ADD CONSTRAINT sn NOT NULL b;", "b")]
    [DataRow("ALTER TABLE public.s ADD CONSTRAINT sn NOT NULL a; ALTER TABLE public.s ALTER COLUMN a ADD GENERATED ALWAYS AS IDENTITY;", "a")]
    public void ANotNullTheParentGetsApartIsGivenToThePartition(string alter, string column)
    {
        var model = Build($"CREATE TABLE public.s (a int, b text) PARTITION BY LIST (a); CREATE TABLE public.s1 (b text, a int); ALTER TABLE public.s ATTACH PARTITION public.s1 FOR VALUES IN (1); {alter}");

        Assert.IsEmpty(Errors(model), string.Join(" | ", Errors(model)));
        var partitionColumn = model.Tables["public.s1"].Columns.Single(candidate => candidate.Name == column);
        Assert.IsFalse(partitionColumn.AllowsNull);
        Assert.AreEqual("sn", partitionColumn.NotNullName);
    }

    [TestMethod]
    public void ANotNullOnTheParentsColumnIsRequiredEvenWhenAConstraintNamesItToo()
        => CollectionAssert.AreEqual(
            new[] { "Partition public.s1 of public.s: column b must be NOT NULL, as public.s's is." },
            Errors(Build("CREATE TABLE public.s (a int, b text NOT NULL) PARTITION BY LIST (a); ALTER TABLE public.s ADD CONSTRAINT sb NOT NULL b; CREATE TABLE public.s1 (a int, b text); ALTER TABLE public.s ATTACH PARTITION public.s1 FOR VALUES IN (1);")));

    [TestMethod]
    public void APartitionCopyingAViewIsNotChecked()
        => Assert.IsEmpty(Errors(Build("CREATE TABLE public.b (x int); CREATE VIEW public.v AS SELECT x FROM public.b; CREATE TABLE public.s (a int, x int) PARTITION BY LIST (a); CREATE TABLE public.s1 (a int, LIKE public.v); ALTER TABLE public.s ATTACH PARTITION public.s1 FOR VALUES IN (1);")));

    [TestMethod]
    public void ASubPartitionIsCheckedAgainstItsOwnParent()
        => CollectionAssert.AreEqual(
            new[] { "Partition public.r11 of public.r1: it lacks column b of public.r1; a partition must have all its parent's columns." },
            Errors(Build("""
                CREATE TABLE public.r (a int, b int) PARTITION BY LIST (a);
                CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1) PARTITION BY LIST (b);
                CREATE TABLE public.r11 (a int);
                ALTER TABLE public.r1 ATTACH PARTITION public.r11 FOR VALUES IN (1);
                """)));
}

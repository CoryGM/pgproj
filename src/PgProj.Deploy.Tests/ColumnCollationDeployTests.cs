using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-356: a column whose collation changes is altered to its type with the new collation, where before the script had no statement for it. A type change keeps
/// the collation the project states, which PostgreSQL would otherwise replace with the new type's default; and a view on the column is dropped and created
/// again around the change, as it is around a type change.
/// </summary>
[TestClass]
public sealed class ColumnCollationDeployTests
{
    [TestMethod]
    [DataRow("""n text COLLATE "C" """, """n text COLLATE "POSIX" """, """ALTER TABLE "public"."t" ALTER COLUMN "n" TYPE text COLLATE "POSIX";""")]
    [DataRow("n text", """n text COLLATE "C" """, """ALTER TABLE "public"."t" ALTER COLUMN "n" TYPE text COLLATE "C";""")]
    [DataRow("""n text COLLATE "C" """, "n text", """ALTER TABLE "public"."t" ALTER COLUMN "n" TYPE text;""")]
    [DataRow("""n varchar(20)[] COLLATE "C" """, """n varchar(20)[] COLLATE pg_catalog."POSIX" """, """ALTER TABLE "public"."t" ALTER COLUMN "n" TYPE varchar(20)[] COLLATE "pg_catalog"."POSIX";""")]
    public void AChangedCollationAltersTheColumnToItsTypeWithTheNewCollation(string before, string after, string expected)
    {
        var statements = Statements(Build($"CREATE TABLE public.t (id int, {before});"), Build($"CREATE TABLE public.t (id int, {after});"));

        CollectionAssert.Contains(statements, expected, string.Join("\n", statements));
    }

    [TestMethod]
    public void ATypeChangeKeepsTheCollationTheProjectStates()
    {
        var statements = Statements(Build("""CREATE TABLE public.t (n varchar(10) COLLATE "C");"""), Build("""CREATE TABLE public.t (n varchar(20) COLLATE "C");"""));

        CollectionAssert.Contains(statements, """ALTER TABLE "public"."t" ALTER COLUMN "n" TYPE varchar(20) COLLATE "C" USING "n"::varchar(20);""", string.Join("\n", statements));
    }

    [TestMethod]
    [DataRow("""COLLATE "C" """, """COLLATE pg_catalog."C" """)]
    [DataRow("COLLATE ci", "COLLATE app.ci")]
    public void OneCollationNamedTwoWaysAltersNothing(string before, string after)
    {
        const string collation = "CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); ";
        var statements = Statements(
            Build(collation + $"CREATE TABLE app.t (n text {before});", ["app", "public"]),
            Build(collation + $"CREATE TABLE app.t (n text {after});", ["app", "public"]));

        Assert.IsFalse(statements.Any(static statement => statement.Contains("ALTER COLUMN", StringComparison.Ordinal)), string.Join("\n", statements));
    }

    [TestMethod]
    public void TwoCollationsNamedAlikeAreAChange()
    {
        // The unqualified name is the one the search path finds: app.ci in the project, other.ci in the database.
        const string collations = "CREATE SCHEMA app; CREATE SCHEMA other; CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); CREATE COLLATION other.ci (provider = icu, locale = 'und'); ";
        var statements = Statements(
            Build(collations + "CREATE TABLE app.t (n text COLLATE other.ci);", ["app", "public"]),
            Build(collations + "CREATE TABLE app.t (n text COLLATE ci);", ["app", "public"]));

        CollectionAssert.Contains(statements, """ALTER TABLE "app"."t" ALTER COLUMN "n" TYPE text COLLATE "ci";""", string.Join("\n", statements));
    }

    [TestMethod]
    public void AViewOnTheColumnIsDroppedBeforeTheChangeAndCreatedAfterIt()
    {
        const string view = " CREATE VIEW public.v AS SELECT t.n FROM public.t t;";
        var live = Build("""CREATE TABLE public.t (id int, n text COLLATE "C");""" + view);
        live.LiveDependencies = [new LiveDependency("view", "public.v", "public.t", "n")];

        var statements = Statements(live, Build("""CREATE TABLE public.t (id int, n text COLLATE "POSIX");""" + view));

        var dropView = statements.IndexOf("DROP VIEW \"public\".\"v\";");
        var alter = statements.FindIndex(static statement => statement.Contains("ALTER COLUMN \"n\" TYPE text COLLATE \"POSIX\"", StringComparison.Ordinal));
        var createView = statements.FindIndex(static statement => statement.StartsWith("CREATE OR REPLACE VIEW \"public\".\"v\"", StringComparison.Ordinal));
        Assert.IsTrue(dropView >= 0 && dropView < alter && alter < createView, string.Join("\n", statements));
    }

    [TestMethod]
    public void APartitionsColumnIsChangedByItsParentAlone()
    {
        const string partition = " CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);";
        var batch = Batch(Build("""CREATE TABLE public.p (id int, n text COLLATE "C") PARTITION BY RANGE (id);""" + partition),
            Build("""CREATE TABLE public.p (id int, n text COLLATE "POSIX") PARTITION BY RANGE (id);""" + partition));
        var statements = Lines(batch);

        Assert.IsEmpty(batch.GetUnsupportedOperations());
        CollectionAssert.Contains(statements, """ALTER TABLE "public"."p" ALTER COLUMN "n" TYPE text COLLATE "POSIX";""", string.Join("\n", statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("ALTER TABLE \"public\".\"p1\" ALTER COLUMN", StringComparison.Ordinal)), string.Join("\n", statements));
    }

    [TestMethod]
    public void APartitionsColumnIsRetypedByItsParentAlone()
    {
        const string partition = " CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);";
        var batch = Batch(Build("CREATE TABLE public.p (id int, a int) PARTITION BY RANGE (id);" + partition), Build("CREATE TABLE public.p (id int, a bigint) PARTITION BY RANGE (id);" + partition));
        var statements = Lines(batch);

        Assert.IsEmpty(batch.GetUnsupportedOperations());
        CollectionAssert.Contains(statements, """ALTER TABLE "public"."p" ALTER COLUMN "a" TYPE bigint USING "a"::bigint;""", string.Join("\n", statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("ALTER TABLE \"public\".\"p1\" ALTER COLUMN", StringComparison.Ordinal)), string.Join("\n", statements));
    }

    [TestMethod]
    public void APartitionKeyColumnsChangeIsRefused()
    {
        var batch = Batch(Build("""CREATE TABLE public.p (n text COLLATE "C") PARTITION BY LIST (n);"""), Build("""CREATE TABLE public.p (n text COLLATE "POSIX") PARTITION BY LIST (n);"""));

        StringAssert.Contains(batch.GetUnsupportedOperations().Single().GenerateSql(), "is in its partition key and changed its collation");
    }

    [TestMethod]
    public void ARenamedColumnIsAlteredByItsNewName()
    {
        var statements = Lines(Batch(Build("""CREATE TABLE public.t (old_n text COLLATE "C");"""), Build("CREATE TABLE public.t (\n-- @renamed-from: old_n\nn text COLLATE \"POSIX\");")));

        var rename = statements.FindIndex(static statement => statement.Contains("RENAME COLUMN \"old_n\" TO \"n\"", StringComparison.Ordinal));
        var alter = statements.IndexOf("""ALTER TABLE "public"."t" ALTER COLUMN "n" TYPE text COLLATE "POSIX";""");
        Assert.IsTrue(rename >= 0 && rename < alter, string.Join("\n", statements));
    }

    private static List<string> Statements(DatabaseModel oldModel, DatabaseModel newModel) => Lines(Batch(oldModel, newModel));

    private static OperationBatch Batch(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static List<string> Lines(OperationBatch batch)
        => batch.Operations
            .Where(static operation => operation is not SchemaCreateOperation)
            .SelectMany(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            .Select(static line => line.Trim())
            .Where(static line => line.Length > 0)
            .ToList();

    private static DatabaseModel Build(string sql, IReadOnlyList<string>? searchPath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath);
}

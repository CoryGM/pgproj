using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-148: a collation is created before the columns and indexes that use it and dropped after them; a column's qualified collation is two identifiers; a change is a drop and a
/// create, except that one something uses is not carried out (PostgreSQL refuses it), so the script names it instead.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CollationDeployTests
{
    private const string Collation = "CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); ";

    [TestMethod]
    public void ACollationIsCreatedBeforeTheColumnThatUsesIt()
    {
        var statements = Statements(Build("CREATE SCHEMA app;"), Build("CREATE SCHEMA app; " + Collation + "CREATE TABLE app.t (n text COLLATE app.ci);"));

        var collationAt = statements.FindIndex(static s => s.StartsWith("CREATE COLLATION", StringComparison.Ordinal));
        var tableAt = statements.FindIndex(static s => s.StartsWith("CREATE TABLE", StringComparison.Ordinal));
        Assert.IsTrue(collationAt >= 0 && collationAt < tableAt, string.Join("\n", statements));
        StringAssert.Contains(statements[tableAt], "COLLATE \"app\".\"ci\"");
    }

    [TestMethod]
    public void ACollationIsWrittenWithItsProviderLocaleAndDeterminism()
    {
        var sql = Statements(Build("CREATE SCHEMA app;"), Build("CREATE SCHEMA app; " + Collation)).Single(static s => s.StartsWith("CREATE COLLATION", StringComparison.Ordinal));

        Assert.AreEqual("CREATE COLLATION \"app\".\"ci\" (\n    PROVIDER = icu,\n    LOCALE = 'und-u-ks-level2',\n    DETERMINISTIC = false\n);", sql);
    }

    [TestMethod]
    public void ALibcCollationIsWrittenWithBothLocales()
    {
        var sql = Statements(Build("CREATE SCHEMA app;"), Build("CREATE SCHEMA app; CREATE COLLATION app.c (locale = 'C');")).Single(static s => s.StartsWith("CREATE COLLATION", StringComparison.Ordinal));

        Assert.AreEqual("CREATE COLLATION \"app\".\"c\" (\n    PROVIDER = libc,\n    LC_COLLATE = 'C',\n    LC_CTYPE = 'C'\n);", sql);
    }

    [TestMethod]
    public void AnIndexKeyKeepsItsQualifiedCollationAsTwoIdentifiers()
    {
        var statements = Statements(
            Build("CREATE SCHEMA app; CREATE TABLE app.t (n text);"),
            Build("CREATE SCHEMA app; " + Collation + "CREATE TABLE app.t (n text); CREATE INDEX t_n ON app.t (n COLLATE app.ci);"));

        StringAssert.Contains(statements.Single(static s => s.StartsWith("CREATE INDEX", StringComparison.Ordinal)), "COLLATE \"app\".\"ci\"");
    }

    [TestMethod]
    public void ARemovedCollationThatNothingUsesIsDropped()
    {
        var statements = Statements(Build("CREATE SCHEMA app; " + Collation), Build("CREATE SCHEMA app;"));

        CollectionAssert.Contains(statements, "DROP COLLATION \"app\".\"ci\";");
    }

    [TestMethod]
    public void AChangedCollationNothingUsesIsDroppedAndCreatedAgain()
    {
        var statements = Statements(
            Build("CREATE SCHEMA app; " + Collation),
            Build("CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'de');"));

        Assert.AreEqual(2, statements.Count, string.Join("\n", statements));
        Assert.AreEqual("DROP COLLATION \"app\".\"ci\";", statements[0]);
        StringAssert.StartsWith(statements[1], "CREATE COLLATION");
    }

    [TestMethod]
    public void AChangedCollationInUseIsBlockedWithAMessageNamingWhatUsesIt()
    {
        var oldModel = Build("CREATE SCHEMA app; " + Collation + "CREATE TABLE app.t (n text COLLATE app.ci);");
        var newModel = Build("CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'de'); CREATE TABLE app.t (n text COLLATE app.ci);");

        var batch = Generate(oldModel, newModel);

        var blocked = batch.GetUnsupportedOperations().Single();
        StringAssert.Contains(blocked.GenerateSql(), "app.t");
        Assert.IsFalse(Sql(batch).Any(static s => s.StartsWith("DROP COLLATION", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("CREATE VIEW app.v AS SELECT n COLLATE app.ci AS m FROM app.t;", "app.v")]
    [DataRow("CREATE TABLE app.c (n text, CONSTRAINT c_k CHECK (n COLLATE app.ci <> ''));", "c_k")]
    [DataRow("CREATE INDEX t_idx ON app.t ((lower(n COLLATE app.ci)));", "t_idx")]
    public void AChangedCollationThatOnlyAnExpressionUsesIsBlocked(string user, string named)
    {
        // G-353: an object that names the collation inside an expression uses it as much as a column does; PostgreSQL refuses to drop it.
        const string table = "CREATE TABLE app.t (n text); ";
        var oldModel = Build("CREATE SCHEMA app; " + Collation + table + user);
        var newModel = Build("CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'de'); " + table + user);

        var batch = Generate(oldModel, newModel);

        var blocked = batch.GetUnsupportedOperations().Single();
        StringAssert.Contains(blocked.GenerateSql(), named);
        Assert.IsFalse(Sql(batch).Any(static s => s.StartsWith("DROP COLLATION", StringComparison.Ordinal)));
    }

    [TestMethod]
    [DataRow("CREATE COLLATION app.o (provider = icu, locale = 'und'); ", "CREATE COLLATION app.o (provider = icu, locale = 'und', deterministic = false); ", "ALTER COLLATION app.o OWNER TO app_owner;", "COLLATION")]
    [DataRow("CREATE TEXT SEARCH DICTIONARY app.o (TEMPLATE = simple); ", "CREATE TEXT SEARCH DICTIONARY app.o (TEMPLATE = snowball, Language = english); ", "ALTER TEXT SEARCH DICTIONARY app.o OWNER TO app_owner;", "TEXT SEARCH DICTIONARY")]
    [DataRow("CREATE TEXT SEARCH CONFIGURATION app.o (PARSER = pg_catalog.\"default\"); ", "CREATE TEXT SEARCH CONFIGURATION app.o (PARSER = public.p); ", "ALTER TEXT SEARCH CONFIGURATION app.o OWNER TO app_owner;", "TEXT SEARCH CONFIGURATION")]
    public void AChangedObjectWithAStatedOwnerIsDroppedCreatedAndGivenItsOwnerAgain(string before, string after, string owner, string kind)
    {
        // G-378: the object's own OWNER TO is not something that uses it; it is put back after the create.
        var batch = Generate(Build("CREATE SCHEMA app; " + before + owner), Build("CREATE SCHEMA app; " + after + owner));

        Assert.AreEqual(0, batch.GetUnsupportedOperations().Count(), string.Join("\n", Sql(batch)));
        var statements = Sql(batch);
        var dropAt = statements.FindIndex(s => s.StartsWith($"DROP {kind} \"app\".\"o\"", StringComparison.Ordinal));
        var createAt = statements.FindIndex(s => s.StartsWith($"CREATE {kind} \"app\".\"o\"", StringComparison.Ordinal));
        var ownerAt = statements.IndexOf($"ALTER {kind} \"app\".\"o\" OWNER TO \"app_owner\";");
        Assert.IsTrue(dropAt >= 0 && dropAt < createAt && createAt < ownerAt, string.Join("\n", statements));
    }

    [TestMethod]
    public void ACopyIsWrittenAsFromItsSourceAndAfterIt()
    {
        var statements = Statements(Build("CREATE SCHEMA app;"), Build("CREATE SCHEMA app; CREATE COLLATION app.copy FROM app.ci; " + Collation + "CREATE COLLATION app.posix FROM \"POSIX\"; CREATE COLLATION app.c FROM pg_catalog.\"C\";"));

        var sources = statements.Where(static s => s.StartsWith("CREATE COLLATION", StringComparison.Ordinal)).ToList();
        CollectionAssert.AreEquivalent(
            new[]
            {
                "CREATE COLLATION \"app\".\"ci\" (\n    PROVIDER = icu,\n    LOCALE = 'und-u-ks-level2',\n    DETERMINISTIC = false\n);",
                "CREATE COLLATION \"app\".\"copy\" FROM \"app\".\"ci\";",
                "CREATE COLLATION \"app\".\"posix\" FROM \"POSIX\";",
                "CREATE COLLATION \"app\".\"c\" FROM \"pg_catalog\".\"C\";",
            },
            sources);
        Assert.IsTrue(sources.FindIndex(static s => s.Contains("\"ci\" (", StringComparison.Ordinal)) < sources.FindIndex(static s => s.Contains("\"copy\" FROM", StringComparison.Ordinal)), string.Join("\n", sources));
    }

    [TestMethod]
    public void ACopyIsDroppedBeforeItsSource()
    {
        var statements = Statements(Build("CREATE SCHEMA app; " + Collation + "CREATE COLLATION app.copy FROM app.ci;"), Build("CREATE SCHEMA app;"));

        var copyAt = statements.FindIndex(static s => s.StartsWith("DROP COLLATION", StringComparison.Ordinal) && s.Contains("\"copy\"", StringComparison.Ordinal));
        var sourceAt = statements.FindIndex(static s => s.StartsWith("DROP COLLATION", StringComparison.Ordinal) && s.Contains("\"ci\"", StringComparison.Ordinal));
        Assert.IsTrue(copyAt >= 0 && copyAt < sourceAt, string.Join("\n", statements));
    }

    private static OperationBatch Generate(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    private static List<string> Sql(OperationBatch batch)
        => batch.Operations
            .Where(static operation => operation is not SchemaCreateOperation)
            .Select(static operation => operation.GenerateSql().Trim().Replace("\r\n", "\n", StringComparison.Ordinal))
            .ToList();

    private static List<string> Statements(DatabaseModel oldModel, DatabaseModel newModel) => Sql(Generate(oldModel, newModel));

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

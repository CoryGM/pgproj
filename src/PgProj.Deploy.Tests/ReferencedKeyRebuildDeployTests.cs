using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-368: a primary key, unique constraint, or unique index that is dropped and created again cannot be dropped while a foreign key references it
/// (PostgreSQL refuses, 2BP01). The foreign keys that reference it are dropped first and added again after it, as the project writes them.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ReferencedKeyRebuildDeployTests
{
    private const string Child = "CREATE TABLE app.c (id int, pid int, CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES app.p (id) MATCH FULL ON DELETE CASCADE ON UPDATE SET NULL DEFERRABLE INITIALLY DEFERRED); "
        + "COMMENT ON CONSTRAINT c_fk ON app.c IS 'the parent'; ";

    [TestMethod]
    [DataRow("CONSTRAINT p_k PRIMARY KEY (id)", "CONSTRAINT p_k PRIMARY KEY (id) INCLUDE (x)")]
    [DataRow("CONSTRAINT p_k UNIQUE (id)", "CONSTRAINT p_k UNIQUE NULLS NOT DISTINCT (id)")]
    [DataRow("CONSTRAINT p_k UNIQUE (id)", "CONSTRAINT p_k UNIQUE (id) INCLUDE (x)")]
    public void AForeignKeyIsDroppedBeforeTheKeyItReferencesAndAddedAgainAfterIt(string before, string after)
    {
        var statements = Statements(
            Build($"CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, {before}); " + Child),
            Build($"CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, {after}); " + Child));

        var dropFk = statements.FindIndex(static s => s.Contains("DROP CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        var dropKey = statements.FindIndex(static s => s.Contains("DROP CONSTRAINT \"p_k\"", StringComparison.Ordinal));
        var addKey = statements.FindIndex(static s => s.Contains("ADD CONSTRAINT \"p_k\"", StringComparison.Ordinal));
        var addFk = statements.FindIndex(static s => s.Contains("ADD CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        var comment = statements.FindIndex(static s => s.StartsWith("COMMENT ON CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        Assert.IsTrue(dropFk >= 0 && dropFk < dropKey && dropKey < addKey && addKey < addFk && addFk < comment, string.Join("\n", statements));
        var fk = statements[addFk];
        StringAssert.Contains(fk, "MATCH FULL");
        StringAssert.Contains(fk, "ON DELETE CASCADE");
        StringAssert.Contains(fk, "ON UPDATE SET NULL");
        StringAssert.Contains(fk, "DEFERRABLE INITIALLY DEFERRED");
        Assert.IsFalse(fk.Contains("NOT VALID", StringComparison.Ordinal), fk);
    }

    [TestMethod]
    public void AForeignKeyWrittenNotValidIsAddedAgainNotValid()
    {
        const string child = "CREATE TABLE app.c (id int, pid int); ALTER TABLE app.c ADD CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES app.p (id) NOT VALID; ";
        var statements = Statements(
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id)); " + child),
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id) INCLUDE (x)); " + child));

        StringAssert.Contains(statements.Single(static s => s.Contains("ADD CONSTRAINT \"c_fk\"", StringComparison.Ordinal)), "NOT VALID");
        Assert.IsFalse(statements.Any(static s => s.Contains("VALIDATE CONSTRAINT \"c_fk\"", StringComparison.Ordinal)), string.Join("\n", statements));
    }

    [TestMethod]
    public void AForeignKeyToAUniqueIndexIsDroppedBeforeTheIndexAndAddedAgainAfterIt()
    {
        const string child = "CREATE TABLE app.c (id int, pid int, CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES app.p (id)); ";
        var statements = Statements(
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int); CREATE UNIQUE INDEX p_u ON app.p (id); " + child),
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int); CREATE UNIQUE INDEX p_u ON app.p (id) INCLUDE (x); " + child));

        var dropFk = statements.FindIndex(static s => s.Contains("DROP CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        var dropIndex = statements.FindIndex(static s => s.StartsWith("DROP INDEX", StringComparison.Ordinal));
        var addIndex = statements.FindIndex(static s => s.StartsWith("CREATE UNIQUE INDEX", StringComparison.Ordinal));
        var addFk = statements.FindIndex(static s => s.Contains("ADD CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        Assert.IsTrue(dropFk >= 0 && dropFk < dropIndex && dropIndex < addIndex && addIndex < addFk, string.Join("\n", statements));
    }

    [TestMethod]
    public void AForeignKeyTheProjectRemovesIsDroppedBeforeTheKey()
    {
        var statements = Statements(
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id)); " + Child),
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id) INCLUDE (x)); CREATE TABLE app.c (id int, pid int);"));

        var dropFk = statements.FindIndex(static s => s.Contains("DROP CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        var dropKey = statements.FindIndex(static s => s.Contains("DROP CONSTRAINT \"p_k\"", StringComparison.Ordinal));
        Assert.IsTrue(dropFk >= 0 && dropFk < dropKey, string.Join("\n", statements));
        Assert.IsFalse(statements.Any(static s => s.Contains("ADD CONSTRAINT \"c_fk\"", StringComparison.Ordinal)), string.Join("\n", statements));
    }

    [TestMethod]
    public void ATableWhoseInternalTriggersAreDisabledHasThemDisabledAgainAfterTheForeignKeyIsAdded()
    {
        const string child = "CREATE TABLE app.c (id int, pid int, CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES app.p (id)); ALTER TABLE app.c DISABLE TRIGGER ALL; ";
        var statements = Statements(
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id)); " + child),
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id) INCLUDE (x)); " + child));

        var addFk = statements.FindIndex(static s => s.Contains("ADD CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        var disable = statements.IndexOf("ALTER TABLE \"app\".\"c\" DISABLE TRIGGER ALL");
        Assert.IsTrue(addFk >= 0 && addFk < disable, string.Join("\n", statements));
        Assert.IsFalse(statements.Any(static s => s.Contains("\"app\".\"p\" DISABLE TRIGGER ALL", StringComparison.Ordinal)), string.Join("\n", statements));
    }

    [TestMethod]
    public void AForeignKeyAddedToTablesWhoseInternalTriggersAreDisabledHasThemDisabledAgain()
    {
        const string tables = "CREATE SCHEMA app; CREATE TABLE app.p (id int PRIMARY KEY); CREATE TABLE app.c (id int, pid int); ALTER TABLE app.c DISABLE TRIGGER ALL; ALTER TABLE app.p DISABLE TRIGGER ALL; ";
        var statements = Statements(Build(tables), Build(tables + "ALTER TABLE app.c ADD CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES app.p (id);"));

        var addFk = statements.FindIndex(static s => s.Contains("ADD CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        Assert.IsTrue(addFk >= 0 && addFk < statements.IndexOf("ALTER TABLE \"app\".\"c\" DISABLE TRIGGER ALL"), string.Join("\n", statements));
        Assert.IsTrue(addFk < statements.IndexOf("ALTER TABLE \"app\".\"p\" DISABLE TRIGGER ALL"), string.Join("\n", statements));
    }

    [TestMethod]
    public void ATableWhoseNameDiffersOnlyInCaseFromAnAddedTableHasItsInternalTriggersDisabledAgainToo()
    {
        // app.c and app."C" are two tables (G-375): the added app.c writing its own DISABLE TRIGGER ALL must not stand in for app."C", whose foreign key is
        // added again around the key it references.
        const string upper = "CREATE TABLE app.\"C\" (id int, pid int, CONSTRAINT c_fk FOREIGN KEY (pid) REFERENCES app.p (id)); ALTER TABLE app.\"C\" DISABLE TRIGGER ALL; ";
        var statements = Statements(
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id)); " + upper),
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id) INCLUDE (x)); " + upper
                + "CREATE TABLE app.c (id int); ALTER TABLE app.c DISABLE TRIGGER ALL; "));

        var addFk = statements.FindIndex(static s => s.StartsWith("ALTER TABLE \"app\".\"C\"", StringComparison.Ordinal) && s.Contains("ADD CONSTRAINT \"c_fk\"", StringComparison.Ordinal));
        var disableUpper = statements.IndexOf("ALTER TABLE \"app\".\"C\" DISABLE TRIGGER ALL");
        Assert.IsTrue(addFk >= 0 && addFk < disableUpper, string.Join("\n", statements));
        Assert.IsTrue(statements.Contains("ALTER TABLE \"app\".\"c\" DISABLE TRIGGER ALL"), string.Join("\n", statements));
    }

    [TestMethod]
    public void AForeignKeyToAnotherKeyOfTheTableIsLeftAlone()
    {
        const string child = "CREATE TABLE app.c (id int, px int, CONSTRAINT c_fk FOREIGN KEY (px) REFERENCES app.p (x)); ";
        var statements = Statements(
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id), CONSTRAINT p_x UNIQUE (x)); " + child),
            Build("CREATE SCHEMA app; CREATE TABLE app.p (id int NOT NULL, x int, CONSTRAINT p_k PRIMARY KEY (id) INCLUDE (x), CONSTRAINT p_x UNIQUE (x)); " + child));

        Assert.IsFalse(statements.Any(static s => s.Contains("\"c_fk\"", StringComparison.Ordinal)), string.Join("\n", statements));
    }

    private static List<string> Statements(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations
            .Where(static operation => operation is not SchemaCreateOperation)
            .SelectMany(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal).Split(";\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(static statement => statement.TrimEnd(';'))
            .Where(static statement => !statement.StartsWith("--", StringComparison.Ordinal))
            .ToList();

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

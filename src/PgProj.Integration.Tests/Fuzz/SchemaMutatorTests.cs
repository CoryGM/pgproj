using System.Collections.Immutable;
using PgProj.Integration.Tests.Fuzz;

namespace PgProj.Integration.Tests;

/// <summary>
/// G-419: the fuzzer's edits are made where PgQuery and PostgreSQL's lexer say, and give the SQL expected; an edit whose target is gone, or that would not
/// parse, is not applied; a case's edits come from its seed alone; and the dump comparison ignores what pgproj does not compare. No server is needed.
/// </summary>
[TestClass]
public sealed class SchemaMutatorTests
{
    private const string Sql = """
        CREATE TABLE s.t (
            id integer PRIMARY KEY,
            n integer NOT NULL DEFAULT 0,
            note text,
            CHECK (n >= 0)
        );
        CREATE INDEX t_n_idx ON s.t (n);
        CREATE VIEW s.v AS SELECT id, n FROM s.t;
        CREATE FUNCTION s.f() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$;
        """;

    [TestMethod]
    [DataRow("AddColumn", "s.t", "", "c text", "    CHECK (n >= 0),\n    c text\n);")]
    [DataRow("AddConstraint", "s.t", "", "UNIQUE (note)", "    CHECK (n >= 0),\n    UNIQUE (note)\n);")]
    [DataRow("DropColumn", "s.t", "note", "", "    n integer NOT NULL DEFAULT 0,\n    CHECK (n >= 0)\n);")]
    [DataRow("DropConstraint", "s.t", "table:CONSTR_CHECK:0", "", "    note text\n);")]
    [DataRow("ChangeConstraint", "s.t", "table:CONSTR_CHECK:0", "", "    CHECK (n >= 0 AND true)\n);")]
    [DataRow("ChangeType", "s.t", "n", "bigint", "    n bigint NOT NULL DEFAULT 0,")]
    [DataRow("ToggleNotNull", "s.t", "n", "", "    n integer DEFAULT 0,")]
    [DataRow("ToggleNotNull", "s.t", "note", "", "    note text NOT NULL,")]
    [DataRow("SetDefault", "s.t", "n", "5", "    n integer NOT NULL DEFAULT 5,")]
    [DataRow("SetDefault", "s.t", "note", "'x'", "    note text DEFAULT 'x',")]
    [DataRow("DropDefault", "s.t", "n", "", "    n integer NOT NULL,")]
    [DataRow("AddIndex", "s.t", "", "CREATE INDEX x ON s.t (note)", ");\n\nCREATE INDEX x ON s.t (note);\nCREATE INDEX t_n_idx")]
    [DataRow("ToggleUnique", "t_n_idx", "", "", "CREATE UNIQUE INDEX t_n_idx ON s.t (n);")]
    [DataRow("ToggleIndexWhere", "t_n_idx", "", "", "CREATE INDEX t_n_idx ON s.t (n) WHERE n IS NOT NULL;")]
    [DataRow("AddViewColumn", "view s.v", "", "7 AS x", "SELECT id, n, 7 AS x FROM s.t;")]
    [DataRow("PrependViewColumn", "view s.v", "", "7 AS x", "SELECT 7 AS x, id, n FROM s.t;")]
    [DataRow("DropViewColumn", "view s.v", "0", "", "SELECT n FROM s.t;")]
    [DataRow("DropViewColumn", "view s.v", "1", "", "SELECT id FROM s.t;")]
    [DataRow("ChangeVolatility", "function s.f", "", "STABLE", "AS $$ SELECT 1 $$ STABLE;")]
    [DataRow("ToggleStrict", "function s.f", "", "", "AS $$ SELECT 1 $$ STRICT;")]
    [DataRow("SetCost", "function s.f", "", "9", "AS $$ SELECT 1 $$ COST 9;")]
    [DataRow("ChangeBody", "function s.f", "", "-- x", "AS $$ SELECT 1 \n-- x\n$$;")]
    [DataRow("DropStatement", "index t_n_idx", "", "", ");\n\nCREATE VIEW s.v")]
    public void AnEditChangesTheTextWhereTheParseTreeSays(string kind, string target, string detail, string sql, string expected)
    {
        var edited = SchemaMutator.Apply(Project(Sql), new FuzzEdit(kind, target, detail, sql));

        Assert.IsNotNull(edited, "the edit applies");
        StringAssert.Contains(edited.Files["a.sql"], expected, edited.Files["a.sql"]);
    }

    [TestMethod]
    public void ARenameFollowsTheNameEverywhereButInBodiesAndOtherNames()
    {
        var project = Project(Sql).With("b.sql", "COMMENT ON COLUMN s.t.n IS 'n stays in a string';");

        var edited = SchemaMutator.Apply(project, new FuzzEdit("Rename", "n", "m"))!;

        StringAssert.Contains(edited.Files["a.sql"], "    m integer NOT NULL DEFAULT 0,");
        StringAssert.Contains(edited.Files["a.sql"], "CHECK (m >= 0)");
        StringAssert.Contains(edited.Files["a.sql"], "CREATE INDEX t_n_idx ON s.t (m);");
        StringAssert.Contains(edited.Files["a.sql"], "SELECT id, m FROM s.t;");
        Assert.AreEqual("COMMENT ON COLUMN s.t.m IS 'n stays in a string';", edited.Files["b.sql"]);
    }

    [TestMethod]
    [DataRow("DropColumn", "s.t", "missing", "")]
    [DataRow("DropStatement", "index gone_idx", "", "")]
    [DataRow("SetDefault", "s.t", "note", "(")]
    [DataRow("SetCost", "function s.nothing", "", "9")]
    public void AnEditWhoseTargetIsGoneOrThatDoesNotParseIsNotApplied(string kind, string target, string detail, string sql)
        => Assert.IsNull(SchemaMutator.Apply(Project(Sql), new FuzzEdit(kind, target, detail, sql)));

    [TestMethod]
    public void ACasesEditsComeFromTheSeedAndTheCaseNumber()
    {
        var corpus = FuzzProject.Read(Path.Combine(AppContext.BaseDirectory, "Fuzz", "Corpus"));
        var settings = new FuzzSettings(419, [1], 4, null, null);

        var once = SchemaFuzzEndToEndTests.EditsFor(corpus, settings, 7);
        var again = SchemaFuzzEndToEndTests.EditsFor(corpus, settings, 7);
        var other = SchemaFuzzEndToEndTests.EditsFor(corpus, settings, 8);

        Assert.HasCount(4, once);
        CollectionAssert.AreEqual(once.ToArray(), again.ToArray());
        CollectionAssert.AreNotEqual(once.ToArray(), other.ToArray());
    }

    [TestMethod]
    public void EveryProposedEditOfTheCorpusParses()
    {
        var corpus = FuzzProject.Read(Path.Combine(AppContext.BaseDirectory, "Fuzz", "Corpus"));
        var random = new Random(1);
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < 300; i++)
        {
            var edit = SchemaMutator.Propose(corpus, random);
            Assert.IsNotNull(edit);
            var edited = SchemaMutator.Apply(corpus, edit);
            Assert.IsNotNull(edited, edit.ToString());
            Assert.IsTrue(edited.Files.All(static file => FuzzStatement.Parse(file.Key, file.Value) is not null), edit.ToString());
            kinds.Add(edit.Kind);
        }

        // Every kind of edit is made on the corpus (DropIndex is a DropStatement).
        Assert.HasCount(22, kinds, string.Join(", ", kinds.Order()));
    }

    [TestMethod]
    public void TheDumpComparisonIgnoresColumnOrderSettingsAndMetaCommands()
    {
        const string one = """
            \restrict abc
            SET statement_timeout = 0;
            SELECT pg_catalog.set_config('search_path', '', false);
            CREATE TABLE s.t (
                id integer NOT NULL,
                n integer
            );
            CREATE FUNCTION s.f() RETURNS integer
                LANGUAGE sql
                AS $$ SELECT 1;
            SELECT 2 $$;
            """;
        const string other = """
            \restrict xyz
            CREATE TABLE s.t (
                n integer,
                id integer NOT NULL
            );
            CREATE FUNCTION s.f() RETURNS integer
                LANGUAGE sql
                AS $$ SELECT 1;
            SELECT 2 $$;
            """;

        var normalized = FuzzDump.Normalize(one);

        CollectionAssert.AreEqual(normalized.ToArray(), FuzzDump.Normalize(other).ToArray());
        CollectionAssert.AreEqual(
            new[] { "CREATE FUNCTION s.f() RETURNS integer LANGUAGE sql AS $$ SELECT 1; SELECT 2 $$;", "CREATE TABLE s.t ( id integer NOT NULL, n integer );" },
            normalized.ToArray());
        CollectionAssert.AreNotEqual(normalized.ToArray(), FuzzDump.Normalize(other.Replace("n integer,", "n bigint,", StringComparison.Ordinal)).ToArray());
    }

    private static FuzzProject Project(string sql)
        => new(ImmutableSortedDictionary.CreateRange(StringComparer.Ordinal, [KeyValuePair.Create("a.sql", sql.Replace("\r\n", "\n", StringComparison.Ordinal))]));
}

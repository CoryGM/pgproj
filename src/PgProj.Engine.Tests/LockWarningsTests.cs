using PgProj.Dependencies;
using PgProj.Deploy;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Engine.Tests;

/// <summary>
/// G-270 (scoped by the user on 2026-10-13): <c>publish</c> names, before anything runs, each change that rewrites, scans, or blocks writes to a table the database already
/// has, and <c>--lock-timeout</c> takes a PostgreSQL duration.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class LockWarningsTests
{
    private const string Table = "CREATE TABLE public.t (id int PRIMARY KEY, a int, v varchar(10), n numeric(8, 2), s text);";

    [TestMethod]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a bigint, v varchar(10), n numeric(8, 2), s text);", "ALTER COLUMN a TYPE rewrites the table")]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int NOT NULL, v varchar(10), n numeric(8, 2), s text);", "ALTER COLUMN a SET NOT NULL scans the whole table")]
    [DataRow(Table + "ALTER TABLE public.t ADD COLUMN b int GENERATED ALWAYS AS IDENTITY;", "ADD COLUMN b (an identity) rewrites")]
    [DataRow(Table + "ALTER TABLE public.t ADD COLUMN b serial;", "ADD COLUMN b (a serial) rewrites")]
    [DataRow(Table + "ALTER TABLE public.t ADD COLUMN b int GENERATED ALWAYS AS (a * 2) STORED;", "ADD COLUMN b (a stored generated column) rewrites")]
    [DataRow(Table + "ALTER TABLE public.t ADD COLUMN b double precision DEFAULT random();", "ADD COLUMN b (a default calling random()) rewrites")]
    [DataRow("CREATE UNLOGGED TABLE public.t (id int PRIMARY KEY, a int, v varchar(10), n numeric(8, 2), s text);", "SET UNLOGGED rewrites")]
    [DataRow(Table + "CREATE INDEX t_a ON public.t (a);", "CREATE INDEX t_a blocks writes")]
    [DataRow(Table + "ALTER TABLE public.t ADD CONSTRAINT t_a_ck CHECK (a > 0);", "ADD CONSTRAINT t_a_ck CHECK scans the whole table")]
    [DataRow(Table + "CREATE TABLE public.r (id int PRIMARY KEY); ALTER TABLE public.t ADD CONSTRAINT t_a_fk FOREIGN KEY (a) REFERENCES public.r;", "ADD CONSTRAINT t_a_fk FOREIGN KEY scans the whole table")]
    [DataRow(Table + "ALTER TABLE public.t ADD CONSTRAINT t_a_uq UNIQUE (a);", "ADD CONSTRAINT t_a_uq builds an index")]
    // G-356: a collation change keeps the type, and the rows.
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int, v varchar(10), n numeric(8, 2), s text COLLATE \"C\");", "ALTER COLUMN s TYPE ... COLLATE rebuilds the indexes on the column")]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int, v varchar(20) COLLATE \"C\", n numeric(8, 2), s text);", "ALTER COLUMN v TYPE ... COLLATE rebuilds the indexes on the column")]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int, v varchar(10), n numeric(8, 2),\n-- @renamed-from: s\nr text COLLATE \"C\");", "ALTER COLUMN r TYPE ... COLLATE rebuilds the indexes on the column")]
    public void AChangeThatRewritesScansOrBlocksIsNamed(string projectSql, string expected)
    {
        var warnings = Find(Table, projectSql);

        StringAssert.Contains(LockWarnings.Describe(warnings), "public.t: " + expected);
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int, v varchar(20), n numeric(8, 2), s text);")]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int, v varchar, n numeric(8, 2), s text);")]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int, v text, n numeric(8, 2), s text);")]
    [DataRow("CREATE TABLE public.t (id int PRIMARY KEY, a int, v varchar(10), n numeric(12, 2), s text);")]
    [DataRow(Table + "ALTER TABLE public.t ADD COLUMN b int DEFAULT 0;")]
    [DataRow(Table + "ALTER TABLE public.t ADD COLUMN b timestamptz DEFAULT now();")]
    [DataRow(Table + "ALTER TABLE public.t ADD COLUMN b int;")]
    [DataRow(Table + "ALTER TABLE public.t ADD CONSTRAINT t_a_ck CHECK (a > 0) NOT VALID;")]
    [DataRow(Table + "COMMENT ON TABLE public.t IS 'x';")]
    public void AChangeThatNeedsNoRewriteScanOrBuildIsNotNamed(string projectSql)
    {
        Assert.IsEmpty(Find(Table, projectSql), LockWarnings.Describe(Find(Table, projectSql)));
    }

    /// <summary>G-392: an enum's rebuild rewrites the tables of the columns of the type, not one whose column's default is all that names it.</summary>
    [TestMethod]
    public void AnEnumRebuildNamesTheColumnsItMovesAndNotOneWhoseDefaultNamesTheEnum()
    {
        const string tables = " CREATE TABLE public.t (id int, m public.mood); CREATE TABLE public.u (id int, note text DEFAULT 'sad'::public.mood);";

        var warnings = Find("CREATE TYPE public.mood AS ENUM ('happy', 'sad', 'meh');" + tables, "CREATE TYPE public.mood AS ENUM ('happy', 'sad');" + tables);

        StringAssert.Contains(LockWarnings.Describe(warnings), "public.t: ALTER COLUMN m TYPE (enum public.mood rebuilt)");
        Assert.DoesNotContain("public.u", LockWarnings.Describe(warnings));
    }

    [TestMethod]
    public void ANewTableIsNotNamedForItsIndexesAndConstraints()
    {
        var warnings = Find(string.Empty, Table + "CREATE INDEX t_a ON public.t (a); ALTER TABLE public.t ADD CONSTRAINT t_a_ck CHECK (a > 0);");

        Assert.IsEmpty(warnings, LockWarnings.Describe(warnings));
    }

    [TestMethod]
    public void ADefaultCallingAProjectFunctionThatIsNotImmutableOrStableIsARewrite()
    {
        const string function = "CREATE FUNCTION public.next_code() RETURNS int LANGUAGE sql AS $$ SELECT 1 $$; CREATE FUNCTION public.fixed_code() RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT 1 $$;";

        StringAssert.Contains(LockWarnings.Describe(Find(Table + function, Table + function + "ALTER TABLE public.t ADD COLUMN b int DEFAULT public.next_code();")), "a default calling next_code(), which is volatile");
        Assert.IsEmpty(Find(Table + function, Table + function + "ALTER TABLE public.t ADD COLUMN b int DEFAULT public.fixed_code();"));
    }

    [TestMethod]
    public void AnIndexOnOnlyAPartitionedTableIsNotNamed()
    {
        // G-412: it is made on the parent alone and builds nothing.
        const string partitioned = "CREATE TABLE public.p (a int) PARTITION BY RANGE (a); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);";

        Assert.IsEmpty(Find(partitioned, partitioned + "CREATE INDEX p_a ON ONLY public.p (a);"));
        StringAssert.Contains(LockWarnings.Describe(Find(partitioned, partitioned + "CREATE INDEX p_a ON public.p (a);")), "public.p: CREATE INDEX p_a blocks writes");
    }

    [TestMethod]
    public void AnAttachedPartitionIndexIsNamedWhenBuiltAndNotWhenAttachedOrRenamed()
    {
        // G-414: a declared partition index on a partition the database has is built there, which blocks its writes; attaching or renaming one in place, or renaming
        // the clone PostgreSQL makes on a new partition, takes its lock only for a moment.
        const string partitioned = "CREATE TABLE public.p (a int) PARTITION BY RANGE (a); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);\n";
        const string parent = partitioned + "CREATE INDEX p_a ON ONLY public.p (a);\n";

        StringAssert.Contains(LockWarnings.Describe(Find(parent, parent + "CREATE INDEX p1_a ON public.p1 (a);\nALTER INDEX public.p_a ATTACH PARTITION public.p1_a;")), "public.p1: CREATE INDEX p1_a blocks writes");
        Assert.IsEmpty(Find(parent + "CREATE INDEX p1_a ON public.p1 (a);", parent + "CREATE INDEX p1_a ON public.p1 (a);\nALTER INDEX public.p_a ATTACH PARTITION public.p1_a;"));
        Assert.IsEmpty(Find(parent + "CREATE INDEX p1_a ON public.p1 (a);\nALTER INDEX public.p_a ATTACH PARTITION public.p1_a;", parent + "CREATE INDEX p1_own ON public.p1 (a);\nALTER INDEX public.p_a ATTACH PARTITION public.p1_own;"));
        Assert.IsEmpty(Find(parent, parent + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (10) TO (20);\nCREATE INDEX p2_own ON public.p2 (a);\nALTER INDEX public.p_a ATTACH PARTITION public.p2_own;"));
    }

    [TestMethod]
    public void AnIndexOnOnlyAPlainTableIsStillNamed()
    {
        // ONLY changes nothing on a table that is not partitioned: the index is built.
        StringAssert.Contains(LockWarnings.Describe(Find(Table, Table + "CREATE INDEX t_a ON ONLY public.t (a);")), "public.t: CREATE INDEX t_a blocks writes");
    }

    private static IReadOnlyList<LockWarning> Find(string liveSql, string projectSql)
    {
        var live = Build(liveSql);
        var project = Build(projectSql);
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));
        return LockWarnings.Find(batch, live, project);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

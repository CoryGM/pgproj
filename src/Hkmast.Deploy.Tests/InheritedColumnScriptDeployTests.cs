// G-459 (package P4)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-440 and G-441: the scripts of the publishes <c>InheritedColumnEndToEndTests</c> runs against a real server (where the rows keep their values and the next diff is
/// empty), statement by statement: a change to an <c>INHERITS</c> parent's column written once, a column left to the child that keeps it, and a child's own
/// generated column changed in place.
/// </summary>
[TestClass]
public sealed class InheritedColumnScriptDeployTests
{
    [TestMethod]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int,\n-- @renamed-from: v\nw int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"p\" RENAME COLUMN \"v\" TO \"w\";",
        DisplayName = "renamed")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); ALTER TABLE ONLY public.k ALTER COLUMN v SET DEFAULT 4;",
        "CREATE TABLE public.p (id int,\n-- @renamed-from: v\nw int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); ALTER TABLE ONLY public.k ALTER COLUMN w SET DEFAULT 4;",
        "ALTER TABLE \"public\".\"p\" RENAME COLUMN \"v\" TO \"w\";",
        DisplayName = "renamed, the child with its own default")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (v int, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int,\n-- @renamed-from: v\nw int); CREATE TABLE public.k (w int, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"p\" RENAME COLUMN \"v\" TO \"w\";",
        DisplayName = "renamed, the child lists it")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, v int, w int DEFAULT 1); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); ALTER TABLE ONLY public.k ALTER COLUMN w SET DEFAULT 4;",
        "ALTER TABLE \"public\".\"p\" ADD COLUMN \"w\" int DEFAULT 1;|ALTER TABLE \"public\".\"k\" ALTER COLUMN \"w\" SET DEFAULT 4;|ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"w\" SET DEFAULT 1;",
        DisplayName = "added, the child with its own default")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, v int, w int DEFAULT 1); CREATE TABLE public.k (w int DEFAULT 4 CONSTRAINT k_nn NOT NULL, z int) INHERITS (public.p); COMMENT ON COLUMN public.k.w IS 'mine'; CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"k\" ADD COLUMN \"w\" int CONSTRAINT \"k_nn\" NOT NULL DEFAULT 4;|ALTER TABLE \"public\".\"p\" ADD COLUMN \"w\" int DEFAULT 1;",
        DisplayName = "added, the child lists it")]
    [DataRow("CREATE TABLE public.p (id int, v int, CONSTRAINT ck CHECK (v > 0)); CREATE TABLE public.k (v int, z int, CONSTRAINT ck CHECK (v > 0)) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, v numeric, CONSTRAINT ck CHECK (v > 0)); CREATE TABLE public.k (v numeric, z int, CONSTRAINT ck CHECK (v > 0)) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"p\" DROP CONSTRAINT \"ck\";|ALTER TABLE \"public\".\"k\" DROP CONSTRAINT \"ck\";|ALTER TABLE \"public\".\"p\" ALTER COLUMN \"v\" TYPE numeric USING \"v\"::numeric;|ALTER TABLE \"public\".\"k\"|ADD CONSTRAINT \"ck\"|CHECK (v > 0) NOT VALID;|ALTER TABLE \"public\".\"k\" VALIDATE CONSTRAINT \"ck\";|ALTER TABLE \"public\".\"p\"|ADD CONSTRAINT \"ck\"|CHECK (v > 0) NOT VALID;|ALTER TABLE \"public\".\"p\" VALIDATE CONSTRAINT \"ck\";",
        DisplayName = "retyped, the child lists it and the CHECK")]
    [DataRow("CREATE TABLE public.p (id int, v int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, v int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"k\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"k\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|ALTER TABLE \"public\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "regenerated, the child lists it")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, v int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p); COMMENT ON COLUMN public.k.x IS 'mine'; CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"k\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|ALTER TABLE \"public\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "added as a generated column, the child lists it")]
    [DataRow("CREATE TABLE public.p (id int, v int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, v int, x int); CREATE TABLE public.k (x int, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"p\" ALTER COLUMN \"x\" DROP EXPRESSION;",
        DisplayName = "made ordinary, the child lists it")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.k (v int, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "moved to the child")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.k (\n-- @renamed-from: v\nw bigint, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"v\";|ALTER TABLE \"public\".\"k\" RENAME COLUMN \"v\" TO \"w\";|ALTER TABLE \"public\".\"k\" ALTER COLUMN \"w\" TYPE bigint USING \"w\"::bigint;",
        DisplayName = "moved to the child, renamed and retyped")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (v int, y int) INHERITS (public.k);",
        "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"v\";|ALTER TABLE ONLY \"public\".\"k\" DROP COLUMN \"v\";",
        DisplayName = "moved to the grandchild")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.k (id int, v int, z int); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"k\" NO INHERIT \"public\".\"p\";|ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "dropped from the parent as the child leaves it")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE TABLE public.z (u int) INHERITS (public.p);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.k (z int, v int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE TABLE public.z (id int, v int, u int);",
        "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"v\";|ALTER TABLE \"public\".\"z\" NO INHERIT \"public\".\"p\";",
        DisplayName = "moved to one child as another leaves")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE TABLE public.a (u int) INHERITS (public.p);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.k (z int, v int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE TABLE public.a (u int) INHERITS (public.p);",
        "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"v\";|ALTER TABLE \"public\".\"a\" DROP COLUMN \"v\";",
        DisplayName = "moved to one child and dropped from another")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.q (id int); CREATE TABLE public.k (v int, z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"v\";|ALTER TABLE ONLY \"public\".\"q\" DROP COLUMN \"v\";",
        DisplayName = "moved from two parents to the child")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"p\" DROP COLUMN \"v\";",
        DisplayName = "dropped from one of two parents")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE TABLE public.s () INHERITS (public.p);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.q (id int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE TABLE public.s (v int) INHERITS (public.p);",
        "ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"v\";|ALTER TABLE \"public\".\"q\" DROP COLUMN \"v\";|ALTER TABLE \"public\".\"k\" DROP COLUMN \"v\";",
        DisplayName = "dropped from two parents, moved to another child of one")]
    [DataRow("CREATE TABLE public.p (id int, v int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int); CREATE TABLE public.q (id int, v int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "ALTER TABLE \"public\".\"p\" DROP COLUMN \"v\";|ALTER TABLE \"public\".\"k\" NO INHERIT \"public\".\"q\";|ALTER TABLE \"public\".\"k\" DROP COLUMN \"v\";",
        DisplayName = "dropped from one parent as the child leaves the other")]
    [DataRow("CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.q (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.q (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.k (z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 3)';|EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 3)';|ALTER TABLE \"public\".\"p\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|ALTER TABLE \"public\".\"q\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"q\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "a generated column from two parents, inherited")]
    [DataRow("CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.q (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.q (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.k (x int, z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 3)';|EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 3)';|ALTER TABLE \"public\".\"p\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|ALTER TABLE \"public\".\"q\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"q\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "a generated column from two parents, listed")]
    [DataRow("CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.q (id int, x int GENERATED ALWAYS AS (id * 2) STORED); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "CREATE TABLE public.p (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.q (id int, x int GENERATED ALWAYS AS (id * 3) STORED); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (public.p, public.q); CREATE TABLE public.g (y int) INHERITS (public.k);",
        "EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';|EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';|ALTER TABLE \"public\".\"p\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|ALTER TABLE \"public\".\"q\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"q\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "a generated column from two parents, the child's own")]
    [DataRow("CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "DROP INDEX \"public\".\"k_x\";|EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';|EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';|CREATE INDEX \"k_x\" ON \"public\".\"k\" USING btree (\"x\");",
        DisplayName = "the child's own expression changes")]
    [DataRow("CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 3) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "DROP INDEX \"public\".\"k_x\";|ALTER TABLE ONLY \"public\".\"p\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"k\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"k\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 7) STORED;|ALTER TABLE \"public\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;|CREATE INDEX \"k_x\" ON \"public\".\"k\" USING btree (\"x\");",
        DisplayName = "both expressions change")]
    [DataRow("CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 2) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "DROP INDEX \"public\".\"k_x\";|EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 2)';|EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 2)';|CREATE INDEX \"k_x\" ON \"public\".\"k\" USING btree (\"x\");",
        DisplayName = "the child's becomes the parent's")]
    [DataRow("CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "DROP INDEX \"public\".\"k_x\";|EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 2)';|EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 2)';|CREATE INDEX \"k_x\" ON \"public\".\"k\" USING btree (\"x\");",
        DisplayName = "the child takes the parent's")]
    [DataRow("CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (x int GENERATED ALWAYS AS (id * 9) STORED, y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (x int GENERATED ALWAYS AS (id * 8) STORED, y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "DROP INDEX \"public\".\"k_x\";|EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';|EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 8)';|CREATE INDEX \"k_x\" ON \"public\".\"k\" USING btree (\"x\");",
        DisplayName = "the child's and the grandchild's change")]
    [DataRow("CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (x int GENERATED ALWAYS AS (id * 9) STORED, y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 3) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (x int GENERATED ALWAYS AS (id * 8) STORED, y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 8)';|ALTER TABLE \"public\".\"p\" DROP COLUMN \"x\";|ALTER TABLE \"public\".\"p\" ADD COLUMN \"x\" int GENERATED ALWAYS AS (id * 3) STORED;",
        DisplayName = "the parent's and the grandchild's change")]
    [DataRow("CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (x int GENERATED ALWAYS AS (id * 9) STORED, y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 7) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (x int GENERATED ALWAYS AS (id * 9) STORED, y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "DROP INDEX \"public\".\"k_x\";|EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * 7)';|CREATE INDEX \"k_x\" ON \"public\".\"k\" USING btree (\"x\");",
        DisplayName = "the child's changes above a grandchild's own")]
    [DataRow("CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (x int GENERATED ALWAYS AS (id * 5) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "CREATE TABLE public.p (x int GENERATED ALWAYS AS (id * 2) STORED, id int); CREATE TABLE public.k (m int DEFAULT 4, x int GENERATED ALWAYS AS (id * m) STORED, z int) INHERITS (public.p); CREATE TABLE public.g (y int) INHERITS (public.k); CREATE INDEX k_x ON public.k (x);",
        "DROP INDEX \"public\".\"k_x\";|ALTER TABLE \"public\".\"k\" ADD COLUMN \"m\" int DEFAULT 4;|EXECUTE 'ALTER TABLE ONLY \"public\".\"k\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * m)';|EXECUTE 'ALTER TABLE ONLY \"public\".\"g\" ALTER COLUMN \"x\" SET EXPRESSION AS (id * m)';|CREATE INDEX \"k_x\" ON \"public\".\"k\" USING btree (\"x\");",
        DisplayName = "the child's changes to use a column added with it")]
    public void TheScriptIsTheOneTheServerRuns(string before, string after, string expected)
        => CollectionAssert.AreEqual(expected.Split('|'), Lines(before, after));

    /// <summary>
    /// The lines of the script that do something, each trimmed: every statement but a schema's creation, those a <c>DO</c> block executes, and a placeholder for
    /// what cannot be done.
    /// </summary>
    internal static string[] Lines(string before, string after)
    {
        var (oldModel, newModel) = (Build(before), Build(after));
        return new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations
            .Where(static operation => operation is not SchemaCreateOperation)
            .SelectMany(static operation => operation.GenerateSql().ReplaceLineEndings("\n").Split('\n'))
            .Select(static line => line.Trim())
            .Where(static line => new[] { "ALTER", "DROP", "CREATE", "ADD ", "CHECK", "EXECUTE", "-- TODO" }.Any(start => line.StartsWith(start, StringComparison.Ordinal)))
            .ToArray();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

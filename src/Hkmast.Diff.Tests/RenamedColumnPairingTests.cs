using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Diff.Tests;

/// <summary>
/// G-421: what mutation testing found untested in how a column rename (<c>@renamed-from</c>, G-277) carries the table's constraints and indexes, and pairs
/// the names PostgreSQL generated from the old column with the project's from the new one (G-289): a foreign key into a table of another schema, an exclusion
/// element that is an expression, a table without renames beside one with them, a name the project states rather than lets PostgreSQL generate, a live name the
/// project keeps, and a name that does not start with the table's.
/// </summary>
[TestClass]
public sealed class RenamedColumnPairingTests
{
    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static ChangeSet Diff(string live, string project) => new DiffEngine().Diff(Build(live), Build(project));

    private static string Describe(ChangeSet changes)
        => string.Join("; ", changes.Added.Select(static c => "+ " + c.NodeId)
            .Concat(changes.Removed.Select(static c => "- " + c.NodeId))
            .Concat(changes.Modified.Select(static c => "~ " + c.NodeId + " " + string.Join(", ", c.Details.Select(static d => $"{d.PropertyName}: {d.OldValue} -> {d.NewValue}")))));

    private static bool TouchesConstraintsOrIndexes(ChangeSet changes)
        => All(changes).Any(static c => c.Kind is ChangeNodeKind.Constraint or ChangeNodeKind.Index);

    private static IEnumerable<(ChangeNodeKind Kind, string NodeId)> All(ChangeSet changes)
        => changes.Added.Select(static c => (c.NodeKind, c.NodeId)).Concat(changes.Removed.Select(static c => (c.NodeKind, c.NodeId))).Concat(changes.Modified.Select(static c => (c.NodeKind, c.NodeId)));

    [TestMethod]
    public void AForeignKeyIntoAnotherSchemasRenamedColumnIsNoChange()
    {
        var changes = Diff(
            """
            CREATE SCHEMA s;
            CREATE TABLE s.a (id int PRIMARY KEY, code text NOT NULL, CONSTRAINT a_code_key UNIQUE (code));
            CREATE TABLE public.b (id int PRIMARY KEY, a_code text, CONSTRAINT b_a_code_fkey FOREIGN KEY (a_code) REFERENCES s.a (code));
            """,
            """
            CREATE SCHEMA s;
            CREATE TABLE s.a (
                id int PRIMARY KEY,
                -- @renamed-from: code
                sku text NOT NULL,
                CONSTRAINT a_code_key UNIQUE (sku));
            CREATE TABLE public.b (id int PRIMARY KEY, a_code text, CONSTRAINT b_a_code_fkey FOREIGN KEY (a_code) REFERENCES s.a (sku));
            """);

        Assert.IsFalse(TouchesConstraintsOrIndexes(changes), Describe(changes));
    }

    [TestMethod]
    public void AnUnqualifiedForeignKeyIntoARenamedColumnIsNoChange()
    {
        var changes = Diff(
            """
            CREATE TABLE a (id int PRIMARY KEY, code text NOT NULL, CONSTRAINT a_code_key UNIQUE (code));
            CREATE TABLE b (id int PRIMARY KEY, a_code text, CONSTRAINT b_a_code_fkey FOREIGN KEY (a_code) REFERENCES a (code));
            """,
            """
            CREATE TABLE a (
                id int PRIMARY KEY,
                -- @renamed-from: code
                sku text NOT NULL,
                CONSTRAINT a_code_key UNIQUE (sku));
            CREATE TABLE b (id int PRIMARY KEY, a_code text, CONSTRAINT b_a_code_fkey FOREIGN KEY (a_code) REFERENCES a (sku));
            """);

        Assert.IsFalse(TouchesConstraintsOrIndexes(changes), Describe(changes));
    }

    [TestMethod]
    public void AForeignKeyWithoutAReferencedSchemaIsTakenAsInItsOwnSchema()
    {
        // The model always resolves the referenced schema; the fallback to the constraint's own schema keeps a reference without one in the same schema (here not public, which a missing schema would otherwise mean).
        const string project = """
            CREATE SCHEMA s;
            CREATE TABLE s.a (
                id int PRIMARY KEY,
                -- @renamed-from: code
                sku text NOT NULL,
                CONSTRAINT a_code_key UNIQUE (sku));
            CREATE TABLE s.b (id int PRIMARY KEY, a_code text, CONSTRAINT b_a_code_fkey FOREIGN KEY (a_code) REFERENCES s.a (sku));
            """;
        var live = Build("""
            CREATE SCHEMA s;
            CREATE TABLE s.a (id int PRIMARY KEY, code text NOT NULL, CONSTRAINT a_code_key UNIQUE (code));
            CREATE TABLE s.b (id int PRIMARY KEY, a_code text, CONSTRAINT b_a_code_fkey FOREIGN KEY (a_code) REFERENCES s.a (code));
            """);
        var foreignKey = live.Constraints.Values.Single(static c => c.Name == "b_a_code_fkey");
        live = live with
        {
            Constraints = new Dictionary<string, ConstraintDefinition>(live.Constraints) { [foreignKey.Key] = foreignKey with { ForeignKeyReferencedSchemaName = null } },
        };

        var changes = new DiffEngine().Diff(live, Build(project));

        Assert.IsFalse(changes.Modified.Any(static c => c.NodeId.EndsWith("b_a_code_fkey", StringComparison.Ordinal)
            && c.Details.Any(static d => d.PropertyName == nameof(ConstraintDefinition.ForeignKeyReferencedColumns))), Describe(changes));
    }

    [TestMethod]
    public void AnExclusionElementThatIsAnExpressionIsRenamedToo()
    {
        var changes = Diff(
            "CREATE TABLE public.t (lo int, hi int, CONSTRAINT t_span_excl EXCLUDE USING gist (int4range(lo, hi) WITH &&));",
            """
            CREATE TABLE public.t (
                -- @renamed-from: lo
                low int,
                hi int,
                CONSTRAINT t_span_excl EXCLUDE USING gist (int4range(low, hi) WITH &&));
            """);

        Assert.IsFalse(TouchesConstraintsOrIndexes(changes), Describe(changes));
    }

    [TestMethod]
    public void ATableWithoutRenamesBesideOneWithThemKeepsOrDropsItsConstraintsAndIndexes()
    {
        const string other = "CREATE TABLE public.u (b int UNIQUE, c int); CREATE INDEX ON public.u (c); CREATE INDEX u_named ON public.u (c, b);";
        var changes = Diff(
            "CREATE TABLE public.t (a int);" + other + " CREATE INDEX u_gone ON public.u (b, c);",
            """
            CREATE TABLE public.t (
                -- @renamed-from: a
                x int);
            """ + other);

        Assert.AreEqual("- public.u_gone", string.Join("; ", All(changes).Where(static c => c.Kind is ChangeNodeKind.Constraint or ChangeNodeKind.Index).Select(static c => "- " + c.NodeId)));
        Assert.IsTrue(changes.Removed.Any(static c => c.NodeId == "public.u_gone"), Describe(changes));
        Assert.IsTrue(changes.Modified.Any(static c => c.NodeId == "public.t.x"), Describe(changes));
    }

    [TestMethod]
    public void AConstraintNamedInTheProjectIsNotPairedWithTheGeneratedName()
    {
        // Only a name PostgreSQL generates follows the column (G-289); one the project states is its own, so the live one is dropped and it is added.
        var changes = Diff(
            "CREATE TABLE public.t (code text UNIQUE);",
            """
            CREATE TABLE public.t (
                -- @renamed-from: code
                sku text,
                CONSTRAINT t_sku_key UNIQUE (sku));
            """);

        Assert.IsTrue(changes.Removed.Any(static c => c.NodeKind == ChangeNodeKind.Constraint && c.NodeId.EndsWith("t_code_key", StringComparison.Ordinal)), Describe(changes));
        Assert.IsTrue(changes.Added.Any(static c => c.NodeKind == ChangeNodeKind.Constraint && c.NodeId.EndsWith("t_sku_key", StringComparison.Ordinal)), Describe(changes));
    }

    [TestMethod]
    public void AnIndexNamedInTheProjectIsNotPairedWithTheGeneratedName()
    {
        var changes = Diff(
            "CREATE TABLE public.t (code text); CREATE INDEX ON public.t (code);",
            """
            CREATE TABLE public.t (
                -- @renamed-from: code
                sku text);
            CREATE INDEX t_sku_idx ON public.t (sku);
            """);

        Assert.IsTrue(changes.Removed.Any(static c => c.NodeKind == ChangeNodeKind.Index && c.NodeId.EndsWith("t_code_idx", StringComparison.Ordinal)), Describe(changes));
        Assert.IsTrue(changes.Added.Any(static c => c.NodeKind == ChangeNodeKind.Index && c.NodeId.EndsWith("t_sku_idx", StringComparison.Ordinal)), Describe(changes));
    }

    [TestMethod]
    public void ALiveConstraintTheProjectKeepsIsNotMovedToTheGeneratedName()
    {
        var changes = Diff(
            "CREATE TABLE public.t (id int, a int, CONSTRAINT t_a_key UNIQUE (a, id));",
            """
            CREATE TABLE public.t (
                id int,
                -- @renamed-from: a
                b int UNIQUE,
                CONSTRAINT t_a_key UNIQUE (b, id));
            """);

        Assert.IsFalse(
            All(changes).Any(static c => c.NodeId.EndsWith("t_a_key", StringComparison.Ordinal)),
            Describe(changes));
        Assert.IsTrue(changes.Added.Any(static c => c.NodeKind == ChangeNodeKind.Constraint && c.NodeId.EndsWith("t_b_key", StringComparison.Ordinal)), Describe(changes));
    }

    [TestMethod]
    public void AShortNameThatDoesNotStartWithTheTablesIsKeptOrDropped()
    {
        var changes = Diff(
            "CREATE TABLE public.t (code text, CONSTRAINT chk CHECK (code <> ''), CONSTRAINT zz CHECK (code <> 'x'));",
            """
            CREATE TABLE public.t (
                -- @renamed-from: code
                sku text,
                CONSTRAINT chk CHECK (sku <> ''));
            """);

        Assert.AreEqual("public.t.zz", string.Join("; ", All(changes).Where(static c => c.Kind is ChangeNodeKind.Constraint or ChangeNodeKind.Index).Select(static c => c.NodeId)));
        Assert.IsTrue(changes.Removed.Any(static c => c.NodeId == "public.t.zz"), Describe(changes));
    }
}

// G-459 (package P6)
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// The text of single statements hkmast writes for an object it holds: an owner on a foreign data wrapper, a server, or a routine with no signature; a sequence's
/// <c>OWNED BY</c> and its drop; a base type's guarded drop; a comment run on its own for <c>--comments-only</c>; and names written without a schema.
/// </summary>
[TestClass]
public sealed class StatementTextDeployTests
{
    [TestMethod]
    [DataRow("foreign data wrapper", "ALTER FOREIGN DATA WRAPPER \"w\" OWNER TO \"o\";")]
    [DataRow("server", "ALTER SERVER \"w\" OWNER TO \"o\";")]
    public void AWrapperOrAServerOwnerIsWrittenByName(string kind, string expected)
    {
        var owner = new OwnerDefinition($"owner:{kind}:w", $"{kind} w") { ObjectKind = kind, ObjectKey = "w", ObjectName = "w", OwnerRole = "o" };

        Assert.AreEqual(expected, Create(owner));
    }

    [TestMethod]
    public void ARoutineOwnerWithoutASignatureHasEmptyParentheses()
    {
        var function = Build("CREATE FUNCTION s.f(a int) RETURNS int LANGUAGE sql AS 'SELECT 1';").Functions.Values.Single() with { Signature = null };
        var owner = new OwnerDefinition("owner:function:s.f(int4)", "function s.f(int4)")
        {
            ObjectKind = "function",
            ObjectKey = "s.f(int4)",
            ObjectName = "f",
            SchemaName = "s",
            OwnerRole = "o",
            Target = function,
        };

        Assert.AreEqual("ALTER FUNCTION \"s\".\"f\"() OWNER TO \"o\";", Create(owner));
    }

    [TestMethod]
    public void ASequenceWithoutASchemaIsHandedToItsColumnByItsNameAlone()
    {
        var sequence = Sequence() with { SchemaName = null, OwnedByTable = "s.\"t.x\"", OwnedByColumn = "c" };

        Assert.AreEqual("ALTER SEQUENCE \"seq\" OWNED BY \"s\".\"t.x\".\"c\";", new SequenceOwnershipOperation { NodeId = sequence.Key, NodeKind = ChangeNodeKind.Sequence, Sequence = sequence }.GenerateSql());
    }

    [TestMethod]
    public void AnIdentitysSequenceIsNotDroppedOnItsOwn()
    {
        Assert.AreEqual(
            "-- Sequence \"public\".\"seq\" is dropped implicitly with its identity column/table; no explicit DROP SEQUENCE required.",
            Drop(Sequence() with { IsIdentityOwned = true }));
    }

    [TestMethod]
    [DataRow("public.t", "c", "DROP SEQUENCE IF EXISTS \"public\".\"seq\";")]
    [DataRow("public.t", null, "DROP SEQUENCE \"public\".\"seq\";")]
    [DataRow(null, "c", "DROP SEQUENCE \"public\".\"seq\";")]
    public void OnlyASequenceOwnedByAColumnIsDroppedIfItExists(string? table, string? column, string expected)
    {
        Assert.AreEqual(expected, Drop(Sequence() with { OwnedByTable = table, OwnedByColumn = column }));
    }

    [TestMethod]
    public void ATableWithoutASchemaIsDroppedByItsNameAlone()
    {
        Assert.AreEqual("DROP TABLE \"t\";", Drop(Build("CREATE TABLE public.t (c int);").Tables.Values.Single() with { SchemaName = null }));
    }

    [TestMethod]
    public void ASequenceWithoutASchemaIsCommentedOnByItsNameAlone()
    {
        var sequence = Sequence() with { SchemaName = null, Comment = "x" };

        StringAssert.Contains(Create(sequence), "COMMENT ON SEQUENCE \"seq\" IS 'x';");
    }

    [TestMethod]
    public void ABaseTypesNameIsEscapedForTheRaiseMessage()
    {
        var type = Build("CREATE SCHEMA s; CREATE TYPE s.\"a'b%c\" (INTERNALLENGTH = 4, INPUT = s.i, OUTPUT = s.o);").Types.Values.Single();

        var sql = Drop(type);

        StringAssert.Contains(sql, "WHERE t.oid = '\"s\".\"a''b%c\"'::pg_catalog.regtype", sql);
        StringAssert.Contains(sql, "RAISE EXCEPTION 'hkmast: base type s.a''b%%c cannot be dropped: DROP TYPE ... CASCADE would also drop %', users;", sql);
        StringAssert.EndsWith(sql.ReplaceLineEndings("\n"), "$hkmast$;\nDROP TYPE \"s\".\"a'b%c\" CASCADE;", sql);
    }

    [TestMethod]
    public void ACommentRunOnItsOwnNamesWhatItIsOnInItsWarning()
    {
        // In lower case, and over a line break (CR LF as well as LF), the head is still the text before IS; a quote in it is doubled in the literal.
        StringAssert.Contains(Comment("comment on column public.\"o'k\".\"a\r\nb\" is 'x'"), "RAISE WARNING 'hkmast publish --comments-only skipped a comment: % (%)', 'comment on column public.\"o''k\".\"a b\"', SQLERRM;");
    }

    [TestMethod]
    public void ACommentWithoutIsIsNamedWhole()
    {
        StringAssert.Contains(Comment("COMMENT ON TABLE t"), "', 'COMMENT ON TABLE t', SQLERRM;");
    }

    [TestMethod]
    public void TheCommentsOfANullBatchAreRefused()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => CommentStatementOperation.CommentsOnly(null!));
    }

    [TestMethod]
    [DataRow("-- only a remark", "")]
    [DataRow("-- a remark\n/* and a block */ COMMENT ON TABLE t IS 'x'", "COMMENT ON TABLE t IS 'x'")]
    public void LeadingRemarksAreLeftOff(string statement, string expected)
    {
        Assert.AreEqual(expected, CommentStatementOperation.WithoutLeadingComments(statement));
    }

    [TestMethod]
    public void ARemovedColumnOrForeignTableCommentIsCleared()
    {
        const string wrapper = "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER srv FOREIGN DATA WRAPPER w; CREATE FOREIGN TABLE public.f (a int) SERVER srv; CREATE TABLE public.t (c int); ";

        var script = Script(wrapper + "COMMENT ON FOREIGN TABLE public.f IS 'x'; COMMENT ON COLUMN public.t.c IS 'y';", wrapper);

        StringAssert.Contains(script, "COMMENT ON FOREIGN TABLE \"public\".\"f\" IS NULL;", script);
        StringAssert.Contains(script, "COMMENT ON COLUMN \"public\".\"t\".\"c\" IS NULL;", script);
    }

    [TestMethod]
    public void ANotNullConstraintsCommentRunsOnlyOnAServerThatStoresIt()
    {
        const string table = "CREATE TABLE public.n (c int CONSTRAINT nn NOT NULL);";

        Assert.AreEqual(
            "DO $hkmast$\nBEGIN\n    IF current_setting('server_version_num')::int >= 180000 THEN\n        COMMENT ON CONSTRAINT \"nn\" ON \"public\".\"n\" IS 'x';\n    END IF;\nEND\n$hkmast$;",
            Script(table, table + " COMMENT ON CONSTRAINT nn ON public.n IS 'x';").Trim());
    }

    [TestMethod]
    public void AStateNotStatedIsWrittenAsEnable()
    {
        var model = Build(
            "CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; CREATE TABLE public.t (c int); "
            + "CREATE TRIGGER trg AFTER INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf(); CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTIFY t;");
        var table = model.Tables.Values.Single();
        var trigger = model.Triggers.Values.Single();
        var rule = model.Rules.Values.Single();

        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ENABLE TRIGGER ALL;\nALTER TABLE \"public\".\"t\" ENABLE TRIGGER \"trg\";",
            new InternalTriggerStateOperation { NodeId = table.Key, NodeKind = ChangeNodeKind.Table, Table = table, Triggers = [trigger] }.GenerateSql());
        Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" ENABLE RULE \"r\";",
            new AlterOperation
            {
                NodeId = rule.Key,
                NodeKind = ChangeNodeKind.Rule,
                Change = new ModifiedChange { NodeId = rule.Key, NodeKind = ChangeNodeKind.Rule, OldNode = rule with { EnabledState = "DISABLE" }, NewNode = rule, Details = [] },
            }.GenerateSql());
    }

    [TestMethod]
    public void APartitionsTriggerStatedEnabledIsLeftAloneWhereTheDatabaseStatesNothing()
    {
        const string tables = "CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; CREATE TABLE public.parted (id int) PARTITION BY RANGE (id); "
            + "CREATE TABLE public.p1 PARTITION OF public.parted FOR VALUES FROM (1) TO (10); CREATE TABLE public.p2 PARTITION OF public.parted FOR VALUES FROM (10) TO (20); "
            + "CREATE TRIGGER aft_row AFTER INSERT ON public.parted FOR EACH ROW EXECUTE FUNCTION public.f(); ALTER TABLE public.p2 DISABLE TRIGGER aft_row; ";

        Assert.AreEqual(string.Empty, Script(tables, tables + "ALTER TABLE public.p1 ENABLE TRIGGER aft_row;").Trim());
    }

    private static string Script(string oldSql, string newSql)
    {
        var oldModel = Build(oldSql);
        var newModel = Build(newSql);
        var generator = new ScriptGenerator();
        return generator.GenerateSqlScript(generator.Generate(new DiffEngine().Diff(oldModel, newModel), new Hkmast.Dependencies.DependencyAnalyzer().Analyze(oldModel, newModel))).ReplaceLineEndings("\n");
    }

    [TestMethod]
    public void ADroppedObjectWithoutItsTableOrSignatureIsWrittenWithAPlaceholder()
    {
        var model = Build(
            "CREATE FUNCTION s.f(a int) RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; CREATE TABLE s.t (c int CONSTRAINT ck CHECK (c > 0)); "
            + "CREATE TRIGGER trg AFTER INSERT ON s.t FOR EACH ROW EXECUTE FUNCTION s.f(); CREATE RULE r AS ON INSERT TO s.t DO ALSO NOTIFY t; CREATE POLICY p ON s.t USING (true);");

        Assert.AreEqual("DROP FUNCTION \"s\".\"f\"();", Drop(model.Functions.Values.Single() with { Signature = null }));
        Assert.AreEqual("-- TODO: Cannot emit DROP TRIGGER for 's.t.trg' without its table.", Drop(model.Triggers.Values.Single() with { TableName = null }));
        Assert.AreEqual("ALTER TABLE \"s\".\"<table>\" DROP CONSTRAINT \"ck\";", Drop(model.Constraints.Values.Single() with { TableName = null }));
        Assert.AreEqual("DROP RULE \"r\" ON \"s\".\"<table>\";", Drop(model.Rules.Values.Single() with { TableName = null }));
        Assert.AreEqual("DROP POLICY \"p\" ON \"s\".\"<table>\";", Drop(model.Policies.Values.Single() with { TableName = null }));
    }

    [TestMethod]
    public void ANodeWithNoDropIsAPlaceholder()
    {
        var owner = new OwnerDefinition("owner:schema:s", "schema s") { ObjectKind = "schema", ObjectKey = "s", ObjectName = "s", OwnerRole = "o" };

        Assert.AreEqual("-- TODO: Generate DROP SQL for Owner 'owner:schema:s'.", new DropOperation { NodeId = owner.Key, NodeKind = ChangeNodeKind.Owner, Node = owner }.GenerateSql());
    }

    [TestMethod]
    public void APartitionsTriggerStatedEnabledIsNotWrittenWhenAnotherPartitionsStateChanges()
    {
        const string tables = "CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$; CREATE TABLE public.parted (id int) PARTITION BY RANGE (id); "
            + "CREATE TABLE public.p1 PARTITION OF public.parted FOR VALUES FROM (1) TO (10); CREATE TABLE public.p2 PARTITION OF public.parted FOR VALUES FROM (10) TO (20); "
            + "CREATE TRIGGER aft_row AFTER INSERT ON public.parted FOR EACH ROW EXECUTE FUNCTION public.f(); ";

        Assert.AreEqual(
            "ALTER TABLE \"public\".\"p2\" ENABLE REPLICA TRIGGER \"aft_row\";",
            Script(tables + "ALTER TABLE public.p2 DISABLE TRIGGER aft_row;", tables + "ALTER TABLE public.p2 ENABLE REPLICA TRIGGER aft_row; ALTER TABLE public.p1 ENABLE TRIGGER aft_row;").Trim());
    }

    private static string Comment(string statement) => new CommentStatementOperation { NodeId = "t", NodeKind = ChangeNodeKind.Table, Statement = statement }.GenerateSql();

    private static SequenceDefinition Sequence() => Build("CREATE SEQUENCE public.seq;").Sequences.Values.Single();

    private static string Create(ISemanticNode node) => new CreateOperation { NodeId = node.Key, NodeKind = ChangeNodeKind.Table, Node = node }.GenerateSql();

    private static string Drop(ISemanticNode node) => new DropOperation { NodeId = node.Key, NodeKind = ChangeNodeKind.Table, Node = node }.GenerateSql();

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

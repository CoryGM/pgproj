using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-376: PostgreSQL allows any character in a quoted name, a dot or a leading or trailing space too. Keys joined names with dots and trimmed them, so
/// <c>"a.b".c</c> and <c>a."b.c"</c>, or <c>" t"</c> and <c>t</c>, were one object to pgproj ("Duplicate Table definition"). A name with a dot or a double
/// quote in it, or a space at either end, is now quoted in a key; every other name keeps the key it had.
/// </summary>
[TestClass]
public sealed class OddNameKeyTests
{
    [TestMethod]
    public void TablesWhoseNamesJoinToTheSameDottedTextAreTwoTables()
    {
        var model = Build("""
            CREATE SCHEMA "a.b";
            CREATE SCHEMA a;
            CREATE TABLE "a.b".c (x int);
            CREATE TABLE a."b.c" (y text);
            """);

        AssertNoErrors(model);
        CollectionAssert.AreEquivalent(new[] { "\"a.b\".c", "a.\"b.c\"" }, model.Tables.Keys.ToArray());
        Assert.AreEqual("\"a.b\".c.x", model.Tables["\"a.b\".c"].Columns.Single().Key);
        Assert.AreEqual("a.\"b.c\".y", model.Tables["a.\"b.c\""].Columns.Single().Key);
    }

    [TestMethod]
    public void ConstraintsWhoseNamesJoinToTheSameDottedTextAreTwoConstraints()
    {
        var model = Build("""
            CREATE TABLE "t.x" (v int, CONSTRAINT c CHECK (v > 0));
            CREATE TABLE t (v int, CONSTRAINT "x.c" CHECK (v > 1));
            """);

        AssertNoErrors(model);
        CollectionAssert.AreEquivalent(new[] { "public.\"t.x\".c", "public.t.\"x.c\"" }, model.Constraints.Keys.ToArray());
    }

    [TestMethod]
    public void ANameWithALeadingOrTrailingSpaceIsNotTheNameWithout()
    {
        var model = Build("""
            CREATE TABLE " t" (x int);
            CREATE TABLE t (y text);
            CREATE TABLE "t " (z date);
            """);

        AssertNoErrors(model);
        CollectionAssert.AreEquivalent(new[] { "public.\" t\"", "public.t", "public.\"t \"" }, model.Tables.Keys.ToArray());
        Assert.AreEqual(" t", model.Tables["public.\" t\""].Name);
        Assert.AreEqual("public.\" t\".x", model.Tables["public.\" t\""].Columns.Single().Key);
    }

    [TestMethod]
    public void AnIndexOnATableWithADotInItsNameFindsItsTable()
    {
        var model = Build("""
            CREATE TABLE "x.y" (v int);
            CREATE INDEX x_y_v_idx ON "x.y" (v);
            """);

        AssertNoErrors(model);
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Message.Contains("missing table", StringComparison.OrdinalIgnoreCase)),
            string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        Assert.AreEqual("public.\"x.y\"", model.Indexes.Values.Single().TableName is { } table ? DatabaseModel.CreateKey("public", table) : null);
    }

    [TestMethod]
    public void ReferencesToOddNamesFindTheirObjects()
    {
        var model = Build("""
            CREATE SCHEMA "s.1";
            CREATE TABLE "s.1"."p.k" (id int PRIMARY KEY);
            CREATE TABLE "s.1"." child" (id int, pid int REFERENCES "s.1"."p.k" (id));
            CREATE SEQUENCE "s.1"."seq.q" OWNED BY "s.1"." child".id;
            CREATE VIEW "s.1"."v.w" AS SELECT id FROM "s.1"."p.k";
            CREATE TABLE "s.1"."inh.c" (extra int) INHERITS ("s.1"."p.k");
            COMMENT ON TABLE "s.1"."p.k" IS 'parent';
            COMMENT ON COLUMN "s.1"."p.k".id IS 'the key';
            """);

        AssertNoErrors(model);
        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Warning),
            string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var foreignKey = model.Constraints.Values.Single(static constraint => constraint.ForeignKeyReferencedTable is not null);
        Assert.AreEqual("p.k", foreignKey.ForeignKeyReferencedTable);
        Assert.AreEqual("parent", model.Tables["\"s.1\".\"p.k\""].Comment);
        Assert.AreEqual("the key", model.Tables["\"s.1\".\"p.k\""].Columns.Single(static column => column.Key == "\"s.1\".\"p.k\".id").Comment);
        Assert.IsTrue(model.Views["\"s.1\".\"v.w\""].ReferencedTables.Contains("\"s.1\".\"p.k\""),
            string.Join(", ", model.Views["\"s.1\".\"v.w\""].ReferencedTables));
        var inherited = model.Tables["\"s.1\".\"inh.c\""].Columns.Select(static column => column.Key).ToArray();
        CollectionAssert.Contains(inherited, "\"s.1\".\"inh.c\".id", string.Join(", ", inherited));
    }

    [TestMethod]
    public void TheObjectsOfATableWithAnOddNameAreFoundAndKeyedApart()
    {
        var model = Build("""
            CREATE SCHEMA "s.1";
            CREATE TABLE "s.1"."t.x" (id int CONSTRAINT "c.k" CHECK (id > 0), " v" text);
            CREATE TABLE "s.1".t (id int CONSTRAINT "x.c.k" CHECK (id > 0));
            CREATE INDEX "i.x" ON "s.1"."t.x" (" v");
            CREATE FUNCTION "s.1".trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TRIGGER "tr.1" BEFORE INSERT ON "s.1"."t.x" FOR EACH ROW EXECUTE FUNCTION "s.1".trg();
            ALTER TABLE "s.1"."t.x" ENABLE ROW LEVEL SECURITY;
            CREATE POLICY "p.1" ON "s.1"."t.x" USING (id > 0);
            COMMENT ON CONSTRAINT "c.k" ON "s.1"."t.x" IS 'the check';
            COMMENT ON TRIGGER "tr.1" ON "s.1"."t.x" IS 'the trigger';
            COMMENT ON POLICY "p.1" ON "s.1"."t.x" IS 'the policy';
            COMMENT ON INDEX "s.1"."i.x" IS 'the index';
            GRANT SELECT ON "s.1"."t.x" TO PUBLIC;
            """);

        AssertNoErrors(model);
        CollectionAssert.AreEquivalent(new[] { "\"s.1\".\"t.x\".\"c.k\"", "\"s.1\".t.\"x.c.k\"" }, model.Constraints.Keys.ToArray());
        Assert.AreEqual("the check", model.Constraints["\"s.1\".\"t.x\".\"c.k\""].Comment);
        Assert.AreEqual("the trigger", model.Triggers["trigger:\"s.1\".\"t.x\".\"tr.1\""].Comment);
        Assert.AreEqual("the policy", model.Policies["policy:\"s.1\".\"t.x\".\"p.1\""].Comment);
        Assert.AreEqual("the index", model.Indexes["\"s.1\".\"i.x\""].Comment);
        Assert.IsTrue(model.Indexes["\"s.1\".\"i.x\""].ReferencedColumns.Contains("\"s.1\".\"t.x\".\" v\""), string.Join(", ", model.Indexes["\"s.1\".\"i.x\""].ReferencedColumns));
        Assert.AreEqual(1, model.Grants.Count, string.Join(", ", model.Grants.Keys));
    }

    [TestMethod]
    [DataRow("public", "MyTable", "public.MyTable")]
    [DataRow("public", "order", "public.order")]
    [DataRow("Sales", "Mixed Case", "Sales.Mixed Case")]
    [DataRow("public", "t_1$", "public.t_1$")]
    [DataRow(null, "plain", "plain")]
    public void AnOrdinaryNameKeepsItsKey(string? schema, string name, string key)
        => Assert.AreEqual(key, DatabaseModel.CreateKey(schema, name));

    [TestMethod]
    public void OrdinaryNamesKeepEveryKindOfKey()
    {
        Assert.AreEqual("public.Orders.Id", DatabaseModel.CreateColumnKey("public", "Orders", "Id"));
        Assert.AreEqual("public.Orders.order_pk", DatabaseModel.CreateConstraintKey("public", "Orders", "order_pk"));
        Assert.AreEqual("trigger:public.Orders.tr", DatabaseModel.CreateTriggerKey("public", "Orders", "tr"));
        Assert.AreEqual("policy:public.Orders.p", DatabaseModel.CreatePolicyKey("public", "Orders", "p"));
        Assert.AreEqual("statistics:public.st", DatabaseModel.CreateStatisticsKey("public", "st"));
        Assert.AreEqual("public.f(int4)", DatabaseModel.CreateRoutineKey("public", "f", "integer"));
    }

    [TestMethod]
    public void OddNamesAreQuotedInEveryKindOfKey()
    {
        Assert.AreEqual("public.\"a.b\".\" c\"", DatabaseModel.CreateColumnKey("public", "a.b", " c"));
        Assert.AreEqual("public.\"t\"\"q\".\"c \"", DatabaseModel.CreateConstraintKey("public", "t\"q", "c "));
        Assert.AreEqual("trigger:public.\"t.x\".tr", DatabaseModel.CreateTriggerKey("public", "t.x", "tr"));
        Assert.AreEqual("policy:\"s.1\".t.p", DatabaseModel.CreatePolicyKey("s.1", "t", "p"));
    }

    private static void AssertNoErrors(DatabaseModel model)
        => Assert.IsFalse(model.HasErrors, string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => diagnostic.Message)));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

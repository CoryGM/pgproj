using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-374: a constraint, a trigger and a policy of one table may share a name in PostgreSQL, since each kind has a namespace of its own. All three were keyed
/// <c>schema.table.name</c>, and the build crashed ("An item with the same key has already been added"). A trigger's and a policy's keys now carry their kind,
/// as a rule's does, and each is still found by the name a statement gives it.
/// </summary>
[TestClass]
public sealed class SameNameTableObjectKeyTests
{
    private const string Sql = """
        CREATE TABLE t (x int CONSTRAINT chk CHECK (x > 0));
        CREATE FUNCTION trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TRIGGER chk BEFORE INSERT ON t FOR EACH ROW EXECUTE FUNCTION trg();
        ALTER TABLE t ENABLE ROW LEVEL SECURITY;
        CREATE POLICY chk ON t USING (x > 0);
        COMMENT ON CONSTRAINT chk ON t IS 'the constraint';
        COMMENT ON TRIGGER chk ON t IS 'the trigger';
        COMMENT ON POLICY chk ON t IS 'the policy';
        """;

    [TestMethod]
    [DataRow("constraint", "trigger", DisplayName = "a constraint and a trigger")]
    [DataRow("constraint", "policy", DisplayName = "a constraint and a policy")]
    [DataRow("trigger", "policy", DisplayName = "a trigger and a policy")]
    public void TwoKindsOfOneTableMayShareAName(string first, string second)
    {
        var parts = new Dictionary<string, string>
        {
            ["constraint"] = "ALTER TABLE t ADD CONSTRAINT chk CHECK (x > 0);",
            ["trigger"] = "CREATE TRIGGER chk BEFORE INSERT ON t FOR EACH ROW EXECUTE FUNCTION trg();",
            ["policy"] = "ALTER TABLE t ENABLE ROW LEVEL SECURITY; CREATE POLICY chk ON t USING (x > 0);",
        };

        var model = Build($"""
            CREATE TABLE t (x int);
            CREATE FUNCTION trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            {parts[first]}
            {parts[second]}
            """);

        Assert.IsFalse(model.HasErrors, string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
    }

    [TestMethod]
    public void EachKindHasAKeyOfItsOwn()
    {
        var model = Build(Sql);

        Assert.IsFalse(model.HasErrors, string.Join(Environment.NewLine, model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        Assert.AreEqual("public.t.chk", model.Constraints.Values.Single().Key);
        Assert.AreEqual("trigger:public.t.chk", model.Triggers.Values.Single().Key);
        Assert.AreEqual("policy:public.t.chk", model.Policies.Values.Single().Key);
        var keys = model.GetAllNodes().Select(static node => node.Key).ToArray();
        Assert.AreEqual(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
    }

    [TestMethod]
    public void EachIsStillFoundByTheNameAStatementGivesIt()
    {
        var model = Build(Sql);

        Assert.AreEqual("the constraint", model.Constraints.Values.Single().Comment);
        Assert.AreEqual("the trigger", model.Triggers.Values.Single().Comment);
        Assert.AreEqual("the policy", model.Policies.Values.Single().Comment);
        Assert.IsTrue(model.TryGetTrigger(DatabaseModel.CreateTriggerKey("public", "t", "chk"), out _));
        Assert.IsTrue(model.TryGetPolicy(DatabaseModel.CreatePolicyKey("public", "t", "chk"), out _));
    }

    [TestMethod]
    public void ADiagnosticNamesATriggerOrAPolicyWithoutTheKindItsKeyCarries()
    {
        var model = Build("""
            CREATE TABLE t (x int);
            CREATE FUNCTION trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TRIGGER tr BEFORE INSERT ON t FOR EACH ROW EXECUTE FUNCTION trg();
            CREATE TRIGGER tr BEFORE UPDATE ON t FOR EACH ROW EXECUTE FUNCTION trg();
            CREATE POLICY p ON t USING (x > 0);
            CREATE POLICY p ON t USING (x > 1);
            """);

        var messages = model.Diagnostics.Select(static diagnostic => diagnostic.Message).ToArray();
        var all = string.Join(Environment.NewLine, messages);
        Assert.IsTrue(messages.Any(static message => message.Contains("'public.t.tr'", StringComparison.Ordinal)), all);
        Assert.IsTrue(messages.Any(static message => message.Contains("'public.t.p'", StringComparison.Ordinal)), all);
        Assert.IsFalse(messages.Any(static message => message.Contains("trigger:", StringComparison.Ordinal) || message.Contains("policy:", StringComparison.Ordinal)), all);
    }

    [TestMethod]
    [DataRow("trigger:public.t.chk", "public.t.chk")]
    [DataRow("policy:public.t.chk", "public.t.chk")]
    public void AMessageShowsTheKeyWithoutTheKindItAlreadyNames(string key, string shown)
        => Assert.AreEqual(shown, DatabaseModel.DisplayKey(key));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

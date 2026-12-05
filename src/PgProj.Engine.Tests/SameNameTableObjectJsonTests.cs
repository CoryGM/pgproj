using System.Text.Json;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Engine.Tests;

/// <summary>
/// G-374: a trigger's and a policy's keys carry their kind, so a constraint, a trigger and a policy of one table can share a name. <c>diff --format json</c>
/// names each as it always has (<c>schema.table.name</c>, beside its kind), not by the key.
/// </summary>
[TestClass]
public sealed class SameNameTableObjectJsonTests
{
    [TestMethod]
    public void TheJsonNamesATriggerAndAPolicyWithoutTheKindTheirKeysCarry()
    {
        var project = new SemanticPipeline().Execute([new PgQueryParser().Parse("""
            CREATE TABLE public.t (x int CONSTRAINT chk CHECK (x > 0));
            CREATE FUNCTION public.trg() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
            CREATE TRIGGER chk BEFORE UPDATE ON public.t FOR EACH ROW EXECUTE FUNCTION public.trg();
            ALTER TABLE public.t ENABLE ROW LEVEL SECURITY;
            CREATE POLICY chk ON public.t USING (x > 0);
            """)]);
        var changes = new DiffEngine().Diff(new SemanticPipeline().Execute([new PgQueryParser().Parse(string.Empty)]), project);

        using var json = JsonDocument.Parse(new CompareResult { Status = CompareStatus.Succeeded, Changes = changes }.ToJson());

        var added = json.RootElement.GetProperty("added").EnumerateArray()
            .Select(static item => item.GetProperty("kind").GetString() + " " + item.GetProperty("id").GetString())
            .ToArray();
        CollectionAssert.IsSubsetOf(new[] { "Constraint public.t.chk", "Trigger public.t.chk", "Policy public.t.chk" }, added, string.Join(", ", added));
    }
}

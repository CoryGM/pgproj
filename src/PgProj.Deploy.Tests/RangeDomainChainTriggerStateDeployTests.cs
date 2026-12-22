using System.Text;
using static PgProj.Deploy.Tests.GeneratorScenario;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-465: three changes the server refused. A range type whose subtype changes under a column was dropped (2BP01); a column over more than 15 domains moved
/// to an enum was cast directly (42846); and a dropped trigger's state was written again after <c>ENABLE TRIGGER ALL</c> on a table with a foreign key (42704).
/// </summary>
[TestClass]
public sealed class RangeDomainChainTriggerStateDeployTests
{
    [TestMethod]
    public void ARangeTypeWhoseSubtypeChangesUnderAColumnIsRefused()
    {
        var script = Script(
            "CREATE TYPE public.r AS RANGE (subtype = int4); CREATE TABLE public.t (id int PRIMARY KEY, v public.r);",
            "CREATE TYPE public.r AS RANGE (subtype = int8); CREATE TABLE public.t (id int PRIMARY KEY, v public.r);");

        Assert.Contains("The range type public.r changes its subtype or another option", script, StringComparison.Ordinal);
        Assert.Contains("public.t use", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DROP TYPE", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ARangeTypeNothingUsesIsStillDroppedAndCreatedAgain()
    {
        var script = Script(
            "CREATE TYPE public.r AS RANGE (subtype = int4);",
            "CREATE TYPE public.r AS RANGE (subtype = int8);");

        Assert.Contains("DROP TYPE \"public\".\"r\";", script, StringComparison.Ordinal);
        Assert.DoesNotContain("changes its subtype", script, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow(15)]
    [DataRow(16)]
    [DataRow(40)]
    public void AColumnOverAnyNumberOfDomainsMovesToAnEnumThroughText(int domains)
    {
        var types = new StringBuilder("CREATE TYPE public.e1 AS ENUM ('a', 'b'); CREATE TYPE public.e2 AS ENUM ('a', 'b'); CREATE DOMAIN public.d1 AS public.e1; ");
        for (var k = 2; k <= domains; k++)
        {
            types.Append($"CREATE DOMAIN public.d{k} AS public.d{k - 1}; ");
        }

        var script = Script(
            $"{types}CREATE TABLE public.t (id int PRIMARY KEY, c public.d{domains});",
            $"{types}CREATE TABLE public.t (id int PRIMARY KEY, c public.e2);");

        Assert.Contains("ALTER COLUMN \"c\" TYPE public.e2 USING \"c\"::text::public.e2;", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void ADroppedTriggersStateIsNotWrittenAfterEnableTriggerAll()
    {
        const string Tables = "CREATE TABLE public.p (id int PRIMARY KEY); CREATE TABLE public.t (id int, pid int REFERENCES public.p); "
            + "CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END'; ";
        var script = Script(
            Tables + "CREATE TRIGGER x BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf(); ALTER TABLE public.t DISABLE TRIGGER ALL;",
            Tables + "ALTER TABLE public.t ENABLE TRIGGER ALL;");

        Assert.Contains("DROP TRIGGER \"x\" ON \"public\".\"t\";", script, StringComparison.Ordinal);
        Assert.Contains("ALTER TABLE \"public\".\"t\" ENABLE TRIGGER ALL;", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DISABLE TRIGGER \"x\"", script, StringComparison.Ordinal);
    }

    [TestMethod]
    public void AKeptTriggersOwnStateIsStillWrittenAfterEnableTriggerAll()
    {
        const string Tables = "CREATE TABLE public.p (id int PRIMARY KEY); CREATE TABLE public.t (id int, pid int REFERENCES public.p); "
            + "CREATE FUNCTION public.tf() RETURNS trigger LANGUAGE plpgsql AS 'BEGIN RETURN NEW; END'; "
            + "CREATE TRIGGER y BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf(); ";
        var script = Script(
            Tables + "CREATE TRIGGER x BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.tf(); ALTER TABLE public.t DISABLE TRIGGER ALL;",
            Tables + "ALTER TABLE public.t ENABLE TRIGGER ALL; ALTER TABLE public.t DISABLE TRIGGER y;");

        Assert.Contains("ALTER TABLE \"public\".\"t\" DISABLE TRIGGER \"y\";", script, StringComparison.Ordinal);
        Assert.DoesNotContain("DISABLE TRIGGER \"x\"", script, StringComparison.Ordinal);
    }
}

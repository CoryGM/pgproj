using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-352: when PostgreSQL has rendered both sides of a trigger's <c>WHEN</c> condition (<see cref="TriggerDefinition.ServerRenderedWhenCondition"/>), the diff compares those
/// renderings, so a row comparison PostgreSQL stores one column at a time is no change, and a real change still is.
/// </summary>
[TestClass]
public sealed class ServerRenderedTriggerConditionDiffTests
{
    private const string Prelude = "CREATE TABLE public.t (a int, b text); CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NULL; END $$;";
    private const string Stored = "old.a IS DISTINCT FROM new.a OR old.b IS DISTINCT FROM new.b";

    [TestMethod]
    public void SameRenderingIsNoChangeEvenWhenTheWrittenConditionsDiffer()
    {
        var live = WithRendering(Build(Stored), Stored);
        var project = WithRendering(Build("(OLD.a, OLD.b) IS DISTINCT FROM (NEW.a, NEW.b)"), Stored);

        Assert.IsEmpty(new DiffEngine().Execute(live, project).ModifiedTriggers);
    }

    [TestMethod]
    public void DifferentRenderingIsAChangeShowingTheConditionsAsWritten()
    {
        var live = WithRendering(Build(Stored), Stored);
        var project = WithRendering(Build("(OLD.a, OLD.b) = (NEW.a, NEW.b)"), "old.a = new.a AND old.b = new.b");

        var result = new DiffEngine().Execute(live, project);

        Assert.HasCount(1, result.ModifiedTriggers);
        var detail = result.ModifiedTriggers[0].Details.Single(static detail => detail.PropertyName == "WhenCondition");
        Assert.AreEqual("(OLD.a, OLD.b) = (NEW.a, NEW.b)", detail.NewValue);
    }

    [TestMethod]
    public void WithoutARenderingOnBothSidesTheCanonicalFormIsComparedAsBefore()
    {
        var live = WithRendering(Build("OLD.a IS DISTINCT FROM NEW.a"), "old.a IS DISTINCT FROM new.a");

        Assert.IsEmpty(new DiffEngine().Execute(live, Build("OLD.a IS DISTINCT FROM NEW.a")).ModifiedTriggers);
        Assert.HasCount(1, new DiffEngine().Execute(live, Build("OLD.b IS DISTINCT FROM NEW.b")).ModifiedTriggers);
    }

    private static DatabaseModel Build(string condition)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Prelude + $"CREATE TRIGGER trg AFTER UPDATE ON public.t FOR EACH ROW WHEN ({condition}) EXECUTE FUNCTION public.f();")]);

    private static DatabaseModel WithRendering(DatabaseModel model, string rendering)
    {
        model.Triggers = model.Triggers.ToDictionary(static entry => entry.Key, entry => entry.Value with { ServerRenderedWhenCondition = rendering }, SqlIdentifiers.NameComparer);
        return model;
    }
}

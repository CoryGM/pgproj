using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-463: an object was dropped while something in the database still depended on it, because only the project's dependencies, and a live object's use of a
/// routine, ordered the drops. A live view of a view dropped and recreated, a live column of a type dropped and recreated, a live index of a table dropped
/// with it, and a live view of a table that becomes a view now come first. (A live view of a view whose output columns change needs the server's columns:
/// <c>LiveDependentDropOrderEndToEndTests</c>.)
/// </summary>
[TestClass]
public sealed class LiveDependentDropOrderDeployTests
{
    [TestMethod]
    public void AnEnumDroppedAndRecreatedWaitsForALiveColumnThatStopsUsingIt()
    {
        var statements = Statements(
            "CREATE TYPE public.mood AS ENUM ('a', 'b', 'c'); CREATE TABLE public.u (id int PRIMARY KEY, m public.mood);",
            "CREATE TYPE public.mood AS ENUM ('a', 'b'); CREATE TABLE public.u (id int PRIMARY KEY, m text);");

        var retype = IndexOf(statements, "ALTER TABLE \"public\".\"u\" ALTER COLUMN \"m\" TYPE text");
        var dropType = IndexOf(statements, "DROP TYPE \"public\".\"mood\"");
        Assert.IsGreaterThanOrEqualTo(0, retype, Show(statements));
        Assert.IsGreaterThan(retype, dropType, Show(statements));
    }

    [TestMethod]
    public void AnIndexWhoseTableIsDroppedIsNotDroppedAfterIt()
    {
        var statements = Statements(
            "CREATE TABLE public.b (id int); CREATE INDEX x ON public.b (id);",
            "CREATE TABLE public.x (id int); CREATE INDEX b ON public.x (id);");

        var dropTable = IndexOf(statements, "DROP TABLE \"public\".\"b\"");
        var dropIndex = IndexOf(statements, "DROP INDEX \"public\".\"x\"");
        Assert.IsGreaterThanOrEqualTo(0, dropTable, Show(statements));
        Assert.IsTrue(dropIndex < dropTable, Show(statements));
    }

    [TestMethod]
    public void ALiveViewOfATableThatBecomesAViewIsDroppedFirstAndCreatedAfter()
    {
        var live = Live(
            "CREATE TABLE public.s (id int); CREATE TABLE public.x (id int); CREATE VIEW public.w AS SELECT id FROM public.x;",
            new LiveDependency("view", "public.w", "public.x", "id"));
        var statements = Statements(live, Build(
            "CREATE TABLE public.s (id int); CREATE VIEW public.x AS SELECT id FROM public.s; CREATE VIEW public.w AS SELECT id FROM public.x;"));

        var dropW = IndexOf(statements, "DROP VIEW \"public\".\"w\"");
        var dropX = IndexOf(statements, "DROP TABLE \"public\".\"x\"");
        var createX = IndexOf(statements, "CREATE OR REPLACE VIEW \"public\".\"x\"");
        var createW = IndexOf(statements, "CREATE OR REPLACE VIEW \"public\".\"w\"");
        Assert.IsGreaterThanOrEqualTo(0, dropW, Show(statements));
        Assert.IsGreaterThan(dropW, dropX, Show(statements));
        Assert.IsGreaterThan(dropX, createX, Show(statements));
        Assert.IsGreaterThan(createX, createW, Show(statements));
    }
}

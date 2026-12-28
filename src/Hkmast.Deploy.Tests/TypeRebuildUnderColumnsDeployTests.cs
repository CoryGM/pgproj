// G-459 (package P3)
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-191, G-119: an enum type that loses a label, or a composite type that retypes a field, under table columns is rebuilt under them: the old one renamed out of the
/// way, the new one created, the columns moved, the old one dropped, each step with its reason. What uses a swapped column with an expression, or a view on it, is
/// rebuilt around the swap; a CHECK the project adds there is only added; the type's grants are given again; a table whose default alone names the enum counts as a use.
/// </summary>
[TestClass]
public sealed class TypeRebuildUnderColumnsDeployTests
{
    private const string Mood = "CREATE TYPE public.mood AS ENUM ('happy', 'sad', 'meh');";

    private const string Fewer = "CREATE TYPE public.mood AS ENUM ('happy', 'sad');";

    private const string Table = "CREATE TABLE public.t (id int, m public.mood); CREATE INDEX t_m ON public.t (id) WHERE m <> 'happy';";

    [TestMethod]
    public void AnEnumRebuiltUnderItsColumnsSaysWhyAtEachStep()
    {
        var batch = Batch(Mood + Table, Fewer + Table);

        Assert.AreEqual(
            "public.t_m is dropped here and recreated below: it uses a column of the enum type public.mood, which is rebuilt under it, and PostgreSQL cannot carry it through the change.",
            ReasonOf(batch, "DROP INDEX \"public\".\"t_m\""));
        Assert.AreEqual(
            "public.mood loses or reorders a label while columns use it: it is kept as mood_hkmast_old, created again below, its columns moved to it, and then dropped.",
            ReasonOf(batch, "ALTER TYPE \"public\".\"mood\" RENAME TO"));
        Assert.AreEqual(
            "The columns of public.mood move to the new type through their text; a row holding a label it no longer has stops the publish.",
            batch.Operations.OfType<EnumSwapOperation>().Single().Reason);
    }

    [TestMethod]
    public void ACompositeRebuiltUnderItsColumnsSaysWhyAtEachStep()
    {
        const string Use = " CREATE TABLE public.t (id int, a public.addr); CREATE INDEX t_a ON public.t (id) WHERE (a).zip <> 'x';";

        var batch = Batch("CREATE TYPE public.addr AS (street text, zip varchar(5), n int);" + Use, "CREATE TYPE public.addr AS (street text, zip varchar(10), n int);" + Use);

        Assert.AreEqual(
            "public.t_a is dropped here and recreated below: it uses a column of the composite type public.addr, which is rebuilt under it, and PostgreSQL cannot carry it through the change.",
            ReasonOf(batch, "DROP INDEX \"public\".\"t_a\""));
        Assert.AreEqual(
            "public.addr retypes a field while columns use it: it is kept as addr_hkmast_old, created again below, its columns moved to it, and then dropped.",
            ReasonOf(batch, "ALTER TYPE \"public\".\"addr\" RENAME TO"));
    }

    [TestMethod]
    public void ACheckTheProjectAddsOnASwappedColumnIsOnlyAdded()
    {
        var statements = Statements(Mood + Table, Fewer + Table + " ALTER TABLE public.t ADD CONSTRAINT t_m_check CHECK (m <> 'sad');");

        Assert.AreEqual(1, statements.Count(static statement => statement.Contains("ADD CONSTRAINT \"t_m_check\"", StringComparison.Ordinal)), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.Contains("DROP CONSTRAINT \"t_m_check\"", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void TheRebuiltEnumIsGrantedAgain()
    {
        const string Grant = " GRANT USAGE ON TYPE public.mood TO app;";

        var statements = Statements(Mood + Table + Grant, Fewer + Table + Grant);

        var create = IndexOf(statements, "CREATE TYPE \"public\".\"mood\" AS ENUM");
        var grant = IndexOf(statements, "GRANT ALL PRIVILEGES ON TYPE \"public\".\"mood\" TO \"app\"");
        Assert.IsTrue(create >= 0 && grant > create, Show(statements));
    }

    [TestMethod]
    public void AViewOnASwappedColumnIsRebuiltAroundTheSwap()
    {
        const string View = " CREATE VIEW public.v AS SELECT m FROM public.t;";

        var batch = Batch(Live(Mood + Table + View, new LiveDependency("view", "public.v", "public.t", "m")), Build(Fewer + Table + View));
        var statements = Statements(batch);

        var drop = statements.IndexOf("DROP VIEW \"public\".\"v\";");
        var rename = IndexOf(statements, "ALTER TYPE \"public\".\"mood\" RENAME TO");
        var create = IndexOf(statements, "CREATE OR REPLACE VIEW \"public\".\"v\"");
        Assert.IsTrue(drop >= 0 && drop < rename && rename < create, Show(statements));
        Assert.AreEqual(
            "public.v is dropped here and recreated below: it uses column public.t.m, which this publish changes, and PostgreSQL won't change it while the view exists.",
            batch.Operations[drop].Reason);
    }

    [TestMethod]
    public void ViewsOnTwoSwappedColumnsOfOneTableAreBothRebuilt()
    {
        const string Types = "CREATE TYPE public.feel AS ENUM ('up', 'down', 'flat');";
        const string Uses = " CREATE TABLE public.t (id int, m public.mood, f public.feel); CREATE VIEW public.vm AS SELECT m FROM public.t; CREATE VIEW public.vf AS SELECT f FROM public.t;";

        var statements = Statements(
            Live(Mood + Types + Uses, new LiveDependency("view", "public.vm", "public.t", "m"), new LiveDependency("view", "public.vf", "public.t", "f")),
            Build(Fewer + Types.Replace(", 'flat'", string.Empty, StringComparison.Ordinal) + Uses));

        Assert.IsGreaterThanOrEqualTo(0, statements.IndexOf("DROP VIEW \"public\".\"vm\";"), Show(statements));
        Assert.IsGreaterThanOrEqualTo(0, statements.IndexOf("DROP VIEW \"public\".\"vf\";"), Show(statements));
    }

    [TestMethod]
    public void ATableWhoseDefaultAloneNamesTheEnumHasItRebuiltUnderIt()
    {
        const string Use = " CREATE TABLE public.u (id int, note text NOT NULL DEFAULT 'sad'::public.mood);";

        var statements = Statements(Mood + Use, Fewer + Use);

        var rename = IndexOf(statements, "ALTER TYPE \"public\".\"mood\" RENAME TO \"mood_hkmast_old\"");
        var move = IndexOf(statements, "ALTER TABLE \"public\".\"u\" ALTER COLUMN \"note\" DROP DEFAULT;\nALTER TABLE \"public\".\"u\" ALTER COLUMN \"note\" SET DEFAULT 'sad'::public.mood;");
        Assert.IsTrue(rename >= 0 && move > rename, Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("DROP TYPE \"public\".\"mood\";", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AnEnumNothingUsesIsDroppedAndCreated_WhateverDefaultsOtherTablesHave()
    {
        const string Other = " CREATE TABLE public.z (n int DEFAULT 1);";

        CollectionAssert.AreEqual(
            new[] { "DROP TYPE \"public\".\"mood\";", "CREATE TYPE \"public\".\"mood\" AS ENUM ('happy', 'sad');" },
            Statements(Mood + Other, Fewer + Other).ToArray());
    }

    [TestMethod]
    public void AnEmptyEnumThatBecomesAnEmptyCompositeIsDroppedAndCreated()
    {
        var statements = Statements("CREATE TYPE public.e AS ENUM ();", "CREATE TYPE public.e AS ();");

        Assert.AreEqual("DROP TYPE \"public\".\"e\";", statements[0], Show(statements));
        Assert.StartsWith("CREATE TYPE \"public\".\"e\" AS (", statements[1], Show(statements));
    }

    [TestMethod]
    public void ATableWhoseLiveDefaultAloneNamesTheEnumHasItRebuiltUnderIt_ThoughTheProjectsDefaultNoLongerDoes()
    {
        // Only the database's default names the type, so only the live table shows the use; PostgreSQL would refuse DROP TYPE under it.
        var batch = Batch(Mood + " CREATE TABLE public.u (id int, note text DEFAULT 'sad'::public.mood);", Fewer + " CREATE TABLE public.u (id int, note text DEFAULT 'sad');");
        var statements = Statements(batch);

        Assert.IsEmpty(Refusals(batch));
        Assert.IsGreaterThanOrEqualTo(0, IndexOf(statements, "ALTER TYPE \"public\".\"mood\" RENAME TO \"mood_hkmast_old\""), Show(statements));
        Assert.IsFalse(statements.Contains("DROP TYPE \"public\".\"mood\";"), Show(statements));
    }
}

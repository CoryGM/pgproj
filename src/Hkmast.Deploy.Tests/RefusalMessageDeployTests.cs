// G-459 (package P3)
using Hkmast.Diff;
using Hkmast.Semantics;
using static Hkmast.Deploy.Tests.GeneratorScenario;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// The refusals <c>publish</c> reports before anything runs, word for word: an object PostgreSQL cannot change in place while something uses it (a domain's collation,
/// G-196; a foreign table's server, G-133; a server's wrapper, G-132; a text search dictionary's template or configuration's parser, G-149; a collation, G-148; a type
/// that becomes an enum, G-190), naming up to five users and counting the rest, and an object in the way that hkmast cannot recreate (G-103, G-105), with the kind
/// <c>publish</c> reports it under.
/// </summary>
[TestClass]
public sealed class RefusalMessageDeployTests
{
    private const string Domain = "CREATE DOMAIN public.d AS text COLLATE \"C\";";

    private const string Servers = "CREATE EXTENSION postgres_fdw; CREATE SERVER remote FOREIGN DATA WRAPPER postgres_fdw; CREATE SERVER other FOREIGN DATA WRAPPER postgres_fdw;";

    private const string ForeignTable = "CREATE FOREIGN TABLE public.ft (a int) SERVER remote;";

    private const string Collation = "CREATE COLLATION public.co (provider = icu, locale = 'en');";

    private const string Routine = "CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT x $$;";

    private const string ChangedRoutine = "CREATE SCHEMA s; CREATE FUNCTION s.f(x int) RETURNS bigint LANGUAGE sql IMMUTABLE AS $$ SELECT x::bigint $$;";

    private const string RoutineReason = "it uses s.f(int4), which this publish drops and creates again (a change CREATE OR REPLACE can't make), and PostgreSQL won't drop it while the";

    [TestMethod]
    [DataRow(1, "public.t1 uses")]
    [DataRow(2, "public.t1, public.t2 use")]
    [DataRow(5, "public.t1, public.t2, public.t3, public.t4, public.t5 use")]
    [DataRow(7, "public.t1, public.t2, public.t3, public.t4, public.t5 and 2 more use")]
    public void ADomainWhoseCollationChangesIsRefusedNamingWhatUsesIt(int tables, string users)
    {
        var uses = Tables(tables, "public.d");

        Assert.AreEqual(
            $"The domain public.d changes its collation, but PostgreSQL cannot do that in place and refuses to drop a domain that {users}. "
                + "hkmast does not rebuild what uses it: create the domain under a new name with the new collation, change those columns to it (ALTER COLUMN ... TYPE new_domain), drop the old domain, and rename the new one.",
            Refusals(Batch(Domain + uses, Domain.Replace("\"C\"", "\"POSIX\"", StringComparison.Ordinal) + uses)).Single());
    }

    [TestMethod]
    [DataRow("SERVER remote", "SERVER other", "moves to another server", false)]
    [DataRow("", "SERVER other", "becomes a foreign table", false)]
    [DataRow("SERVER remote", "", "stops being a foreign table", false)]
    [DataRow("SERVER remote", "SERVER other", "moves to another server", true)]
    public void AForeignTableThatCannotChangeInPlaceIsRefusedNamingWhatUsesIt(string before, string after, string change, bool twoUsers)
    {
        var views = "CREATE VIEW public.v AS SELECT a FROM public.ft;" + (twoUsers ? "CREATE VIEW public.w AS SELECT a FROM public.ft;" : string.Empty);

        Assert.AreEqual(
            $"The foreign table public.ft {change}, which PostgreSQL cannot do in place, so it would have to be dropped and created again, and {(twoUsers ? "public.v, public.w use" : "public.v uses")} it. "
                + "hkmast does not rebuild what uses a foreign table: change those objects first, or make the change by hand.",
            Refusals(Batch(Servers + Table(before) + views, Servers + Table(after) + views)).Single());

        static string Table(string server) => server.Length == 0 ? "CREATE TABLE public.ft (a int);" : ForeignTable.Replace("SERVER remote", server, StringComparison.Ordinal);
    }

    [TestMethod]
    [DataRow(false, "foreign table public.f1 is")]
    [DataRow(true, "foreign tables public.f1, public.f2 are")]
    public void AServerWhoseWrapperChangesIsRefusedNamingTheForeignTablesOnIt(bool two, string tables)
    {
        var sql = "CREATE FOREIGN DATA WRAPPER w1; CREATE FOREIGN DATA WRAPPER w2; CREATE SERVER sv FOREIGN DATA WRAPPER w1; CREATE FOREIGN TABLE public.f1 (a int) SERVER sv;"
            + (two ? "CREATE FOREIGN TABLE public.f2 (a int) SERVER sv;" : string.Empty);

        Assert.AreEqual(
            $"The server server:sv changes its wrapper or TYPE, which PostgreSQL cannot do in place, so it would have to be dropped and created again, and the {tables} on it. "
                + "Make the change by hand, or move the foreign tables first.",
            Refusals(Batch(sql, sql.Replace("WRAPPER w1;", "WRAPPER w2;", StringComparison.Ordinal))).Single());
    }

    [TestMethod]
    public void ADictionaryWhoseTemplateChangesIsRefusedNamingTheConfigurationThatUsesIt()
    {
        const string Sql = "CREATE TEXT SEARCH DICTIONARY public.dict (TEMPLATE = simple); CREATE TEXT SEARCH CONFIGURATION public.cfg (PARSER = default); "
            + "ALTER TEXT SEARCH CONFIGURATION public.cfg ADD MAPPING FOR word WITH public.dict;";

        Assert.AreEqual(
            "The text search dictionary public.dict changed its template, but PostgreSQL cannot alter that and refuses to drop one that public.cfg uses. "
                + "hkmast does not rebuild what uses it: create the dictionary under a new name, point the configurations that use it at the new one, and drop the old one.",
            Refusals(Batch(Sql, Sql.Replace("TEMPLATE = simple", "TEMPLATE = snowball, Language = english", StringComparison.Ordinal))).Single());
    }

    [TestMethod]
    public void AConfigurationWhoseParserChangesIsRefusedNamingWhatUsesIt()
    {
        const string Sql = "CREATE TEXT SEARCH CONFIGURATION public.cfg (PARSER = default); CREATE TABLE public.t (d text); "
            + "CREATE INDEX t_d ON public.t USING gin (to_tsvector('public.cfg'::regconfig, d));";

        Assert.AreEqual(
            "The text search configuration public.cfg changed its parser, but PostgreSQL cannot alter that and refuses to drop one that public.t_d uses. "
                + "hkmast does not rebuild what uses it: create the configuration under a new name, move what uses it, and drop the old one.",
            Refusals(Batch(Sql, Sql.Replace("PARSER = default", "PARSER = public.prs", StringComparison.Ordinal))).Single());
    }

    [TestMethod]
    [DataRow(1, "public.t1 uses")]
    [DataRow(2, "public.t1, public.t2 use")]
    [DataRow(5, "public.t1, public.t2, public.t3, public.t4, public.t5 use")]
    [DataRow(7, "public.t1, public.t2, public.t3, public.t4, public.t5 and 2 more use")]
    public void ACollationThatChangesIsRefusedNamingUpToFiveUsers(int tables, string users)
    {
        var uses = Tables(tables, "text COLLATE public.co");

        Assert.AreEqual(
            $"The collation public.co changed its definition, but PostgreSQL cannot alter that and refuses to drop one that {users}. "
                + "hkmast does not rebuild what uses it: create the collation under a new name, move the columns and indexes to it, and drop the old one.",
            Refusals(Batch(Collation + uses, Collation.Replace("'en'", "'de'", StringComparison.Ordinal) + uses)).Single());
    }

    [TestMethod]
    [DataRow(1, "public.t1 uses")]
    [DataRow(2, "public.t1, public.t2 use")]
    public void ATypeThatBecomesAnEnumUnderItsColumnsIsRefusedNamingThem(int tables, string users)
    {
        var uses = Tables(tables, "public.x");

        Assert.AreEqual(
            "The enum type public.x loses or reorders a label, which PostgreSQL cannot do in place, so hkmast rebuilds the type under the columns that use it; "
                + $"it cannot here: {users} it. "
                + "Change that use first, or make the change by hand: rename the type, create the new one, change the columns to it (ALTER COLUMN ... TYPE ... USING column::text::new_type), and drop the old type. "
                + "Adding a label, and renaming one marked -- @renamed-label: old -> new above the CREATE TYPE, are done in place.",
            Refusals(Batch("CREATE TYPE public.x AS (a int);" + uses, "CREATE TYPE public.x AS ENUM ('a');" + uses)).Single());
    }

    [TestMethod]
    [DataRow("policy", "policy:other.t.p", ChangeNodeKind.Policy)]
    [DataRow("trigger", "trigger:other.t.tr", ChangeNodeKind.Trigger)]
    [DataRow("function", "other.g(int4)", ChangeNodeKind.Function)]
    [DataRow("procedure", "other.p(int4)", ChangeNodeKind.Procedure)]
    [DataRow("operator", "other.+(int4,int4)", ChangeNodeKind.Operator)]
    [DataRow("rule", "rule:other.t.r", ChangeNodeKind.Rule)]
    [DataRow("view", "other.v", ChangeNodeKind.View)]
    [DataRow("default", "other.t.code", ChangeNodeKind.View)]
    [DataRow("domain check", "other.d.d_check", ChangeNodeKind.View)]
    public void AnObjectInTheWayThatIsNotInTheProjectIsRefusedUnderItsKind(string kind, string key, ChangeNodeKind nodeKind)
    {
        var blocked = Batch(Live(Routine, new LiveDependency(kind, key, "s.f(int4)", null, "routine")), Build(ChangedRoutine)).GetUnsupportedOperations().OfType<BlockedOperation>().Single();

        Assert.AreEqual(nodeKind, blocked.NodeKind);
        Assert.AreEqual(
            $"The {kind} {DatabaseModel.ShownKey(key)} must be dropped and recreated because {RoutineReason} {kind} exists, but it is not in this project, so hkmast cannot recreate it. "
                + "Add it to the project (or to its \"schemas\"), or drop it first.",
            blocked.Message);
    }

    [TestMethod]
    public void AGeneratedColumnInTheWayIsRefusedAsATablesChange()
    {
        var blocked = Batch(Live(Routine, new LiveDependency("generated column", "other.t.g", "s.f(int4)", null, "routine")), Build(ChangedRoutine))
            .GetUnsupportedOperations().OfType<BlockedOperation>().Single();

        Assert.AreEqual(ChangeNodeKind.Table, blocked.NodeKind);
        Assert.AreEqual(
            $"The generated column other.t.g is in the way because {RoutineReason} generated column exists. PostgreSQL cannot change it in place, so hkmast does not "
                + "drop and re-add it. Remove the generated column in one publish, make this change, and add it back in the next.",
            blocked.Message);
    }

    [TestMethod]
    public void SomethingHkmastDoesNotModelInTheWayIsRefusedSayingSo()
    {
        var blocked = Batch(Live(Routine, new LiveDependency("other", "cast from integer to s.money", "s.f(int4)", null, "routine")), Build(ChangedRoutine))
            .GetUnsupportedOperations().OfType<BlockedOperation>().Single();

        Assert.AreEqual(
            $"cast from integer to s.money is in the way because {RoutineReason} other exists. It is not something hkmast models, so it can't be recreated: drop it first, "
                + "or change the routine only in ways CREATE OR REPLACE can make (the body, not its arguments or return type).",
            blocked.Message);
    }

    [TestMethod]
    public void ADefaultOnAViewColumnInTheWayIsRefused()
    {
        const string View = "CREATE TABLE s.t (n int); CREATE VIEW s.v AS SELECT n FROM s.t; ALTER VIEW s.v ALTER COLUMN n SET DEFAULT s.f(1);";

        var batch = Batch(Live(Routine + View, new LiveDependency("default", "s.v.n", "s.f(int4)", null, "routine")), Build(ChangedRoutine + View));

        Assert.AreEqual(
            $"The default s.v.n must be dropped and recreated because {RoutineReason} default exists, but it is not in this project, so hkmast cannot recreate it. "
                + "Add it to the project (or to its \"schemas\"), or drop it first.",
            Refusals(batch).Single());
    }

    private static string Tables(int count, string type)
        => string.Concat(Enumerable.Range(1, count).Select(index => $"CREATE TABLE public.t{index} (c {type});"));

    [TestMethod]
    public void ADomainChangingItsCollationAndMoreIsStillRefusedForItsCollation()
    {
        var refusals = Refusals(Batch("CREATE DOMAIN public.d AS text COLLATE \"C\" DEFAULT 'a'; CREATE TABLE public.t (x public.d);",
            "CREATE DOMAIN public.d AS text COLLATE \"POSIX\" DEFAULT 'b'; CREATE TABLE public.t (x public.d);"));

        Assert.HasCount(1, refusals);
        Assert.StartsWith("The domain public.d changes its collation, but PostgreSQL cannot do that in place and refuses to drop a domain that public.t uses.", refusals[0]);
    }
}

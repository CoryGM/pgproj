// G-459 (package P2)
using static Hkmast.Deploy.Tests.P2DeploySupport;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// What an object other than a table changes in place: a comment cleared, a trigger's or rule's state, and an index's or a key's rename, attachment, cluster,
/// replica identity, storage parameters, validation, and comments, each only when it changed and in that order.
/// </summary>
[TestClass]
public sealed class InPlaceObjectAlterDeployTests
{
    private const string TriggerTable = "CREATE TABLE public.t (a int); CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$BEGIN RETURN NEW; END$$; "
        + "CREATE TRIGGER tr BEFORE INSERT ON public.t FOR EACH ROW EXECUTE FUNCTION public.f(); ";

    private const string PartitionedTrigger = """
        CREATE FUNCTION public.f() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END $$;
        CREATE TABLE public.parted (a int) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.parted FOR VALUES FROM (1) TO (10);
        CREATE TRIGGER aft_row AFTER INSERT ON public.parted FOR EACH ROW EXECUTE FUNCTION public.f();

        """;

    [TestMethod]
    public void ACollationsCommentTakenAwayIsCleared()
        => Assert.AreEqual(
            "COMMENT ON COLLATION \"public\".\"c1\" IS NULL;",
            Alter("CREATE COLLATION public.c1 (provider = icu, locale = 'und'); COMMENT ON COLLATION public.c1 IS 'x';", "CREATE COLLATION public.c1 (provider = icu, locale = 'und');"));

    [TestMethod]
    public void AStatisticsObjectsCommentIsSetAndCleared()
    {
        const string statistics = "CREATE TABLE public.t (a int, b int); CREATE STATISTICS public.s1 ON a, b FROM public.t;";

        Assert.AreEqual("COMMENT ON STATISTICS \"public\".\"s1\" IS NULL;", Alter(statistics + " COMMENT ON STATISTICS public.s1 IS 'x';", statistics));
        Assert.AreEqual("COMMENT ON STATISTICS \"public\".\"s1\" IS 'y';", Alter(statistics, statistics + " COMMENT ON STATISTICS public.s1 IS 'y';"));
    }

    [TestMethod]
    public void ATriggersStateAndCommentAreEachChanged()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DISABLE TRIGGER \"tr\";\nCOMMENT ON TRIGGER \"tr\" ON \"public\".\"t\" IS 'y';",
            Alter(TriggerTable + "COMMENT ON TRIGGER tr ON public.t IS 'x';", TriggerTable + "ALTER TABLE public.t DISABLE TRIGGER tr; COMMENT ON TRIGGER tr ON public.t IS 'y';"));

    [TestMethod]
    public void ATriggersCommentAloneLeavesItsStateAlone()
        => Assert.AreEqual(
            "COMMENT ON TRIGGER \"tr\" ON \"public\".\"t\" IS 'y';",
            Alter(TriggerTable + "ALTER TABLE public.t DISABLE TRIGGER tr;", TriggerTable + "ALTER TABLE public.t DISABLE TRIGGER tr; COMMENT ON TRIGGER tr ON public.t IS 'y';"));

    [TestMethod]
    public void ATriggersStateAloneLeavesItsCommentAlone()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DISABLE TRIGGER \"tr\";",
            Alter(TriggerTable + "COMMENT ON TRIGGER tr ON public.t IS 'x';", TriggerTable + "ALTER TABLE public.t DISABLE TRIGGER tr; COMMENT ON TRIGGER tr ON public.t IS 'x';"));

    [TestMethod]
    public void APartitionsTriggerStateChangesWithTheTriggersComment()
        => Assert.AreEqual(
            "COMMENT ON TRIGGER \"aft_row\" ON \"public\".\"parted\" IS 'c';\nALTER TABLE \"public\".\"p1\" DISABLE TRIGGER \"aft_row\";",
            Alter(PartitionedTrigger, PartitionedTrigger + "ALTER TABLE public.p1 DISABLE TRIGGER aft_row; COMMENT ON TRIGGER aft_row ON public.parted IS 'c';"));

    [TestMethod]
    public void ARulesStateIsChangedOnItsTable()
        => Assert.AreEqual(
            "ALTER TABLE \"public\".\"t\" DISABLE RULE \"r\";",
            Alter("CREATE TABLE public.t (a int); CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTHING;", "CREATE TABLE public.t (a int); CREATE RULE r AS ON INSERT TO public.t DO ALSO NOTHING; ALTER TABLE public.t DISABLE RULE r;"));

    [TestMethod]
    public void AnIndexsClusterReplicaIdentityAndCommentAreEachSet()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.t (a int NOT NULL); CREATE UNIQUE INDEX i ON public.t (a);",
            "CREATE TABLE public.t (a int NOT NULL); CREATE UNIQUE INDEX i ON public.t (a); ALTER TABLE public.t CLUSTER ON i; ALTER TABLE public.t REPLICA IDENTITY USING INDEX i; COMMENT ON INDEX public.i IS 'x';"));

        CollectionAssert.Contains(
            alters.ToArray(),
            "ALTER TABLE \"public\".\"t\" CLUSTER ON \"i\";\nALTER TABLE \"public\".\"t\" REPLICA IDENTITY USING INDEX \"i\";\nCOMMENT ON INDEX \"public\".\"i\" IS 'x';",
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void AnIndexsReplicaIdentityAloneIsSetAlone()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.t (a int NOT NULL); CREATE UNIQUE INDEX i ON public.t (a);",
            "CREATE TABLE public.t (a int NOT NULL); CREATE UNIQUE INDEX i ON public.t (a); ALTER TABLE public.t REPLICA IDENTITY USING INDEX i;"));

        CollectionAssert.Contains(alters.ToArray(), "ALTER TABLE \"public\".\"t\" REPLICA IDENTITY USING INDEX \"i\";", string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void ARenamedIndexIsRenamedFirstThenChangedUnderItsNewName()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.t (id int, code text); CREATE INDEX ON public.t (code) WITH (fillfactor = 80);",
            "CREATE TABLE public.t (id int,\n-- @renamed-from: code\nsku text); CREATE INDEX ON public.t (sku) WITH (fillfactor = 80, deduplicate_items = off); COMMENT ON INDEX t_sku_idx IS 'c';"));

        CollectionAssert.Contains(
            alters.ToArray(),
            "ALTER INDEX \"public\".\"t_code_idx\" RENAME TO \"t_sku_idx\";\nALTER INDEX \"public\".\"t_sku_idx\" SET (deduplicate_items = off);\nCOMMENT ON INDEX \"public\".\"t_sku_idx\" IS 'c';",
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void AnIndexsOptionsTakenAwayAreResetTogether()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.t (id int, code text); CREATE INDEX i ON public.t (code) WITH (fillfactor = 70, deduplicate_items = off);",
            "CREATE TABLE public.t (id int, code text); CREATE INDEX i ON public.t (code);"));

        CollectionAssert.Contains(alters.ToArray(), "ALTER INDEX \"public\".\"i\" RESET (fillfactor, deduplicate_items);", string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void AnIndexsOptionsAddedAreSetTogether()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.t (id int, code text); CREATE INDEX i ON public.t (code);",
            "CREATE TABLE public.t (id int, code text); CREATE INDEX i ON public.t (code) WITH (fillfactor = 70, deduplicate_items = off);"));

        CollectionAssert.Contains(alters.ToArray(), "ALTER INDEX \"public\".\"i\" SET (fillfactor = 70, deduplicate_items = off);", string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void APartitionsIndexIsAttachedThenCommented()
    {
        const string tables = "CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a); CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1); "
            + "CREATE INDEX p_a_idx ON ONLY public.p USING btree (a); CREATE INDEX x1 ON public.p1 USING btree (a); ";
        var alters = Alters(Batch(tables, tables + "ALTER INDEX p_a_idx ATTACH PARTITION x1; COMMENT ON INDEX x1 IS 'c';"));

        CollectionAssert.Contains(alters.ToArray(), "ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"x1\";\nCOMMENT ON INDEX \"public\".\"x1\" IS 'c';", string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void ARenamedKeyIsRenamedThenItsIndexOptionsAndCommentsChanged()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.t (id int, email text UNIQUE WITH (fillfactor = 70)); COMMENT ON CONSTRAINT t_email_key ON public.t IS 'a';",
            "CREATE TABLE public.t (id int,\n-- @renamed-from: email\nemail_address text UNIQUE WITH (fillfactor = 80)); COMMENT ON CONSTRAINT t_email_address_key ON public.t IS 'b'; COMMENT ON INDEX t_email_address_key IS 'i';"));

        CollectionAssert.Contains(
            alters.ToArray(),
            "ALTER TABLE \"public\".\"t\" RENAME CONSTRAINT \"t_email_key\" TO \"t_email_address_key\";\nALTER INDEX \"public\".\"t_email_address_key\" SET (fillfactor = 80);\n"
                + "COMMENT ON CONSTRAINT \"t_email_address_key\" ON \"public\".\"t\" IS 'b';\nCOMMENT ON INDEX \"public\".\"t_email_address_key\" IS 'i';",
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void AKeysClusterReplicaIdentityAndCommentAreEachSet()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.t (a int NOT NULL, CONSTRAINT k UNIQUE (a));",
            "CREATE TABLE public.t (a int NOT NULL, CONSTRAINT k UNIQUE (a)); ALTER TABLE public.t CLUSTER ON k; ALTER TABLE public.t REPLICA IDENTITY USING INDEX k; COMMENT ON CONSTRAINT k ON public.t IS 'x';"));

        CollectionAssert.Contains(
            alters.ToArray(),
            "ALTER TABLE \"public\".\"t\" CLUSTER ON \"k\";\nALTER TABLE \"public\".\"t\" REPLICA IDENTITY USING INDEX \"k\";\nCOMMENT ON CONSTRAINT \"k\" ON \"public\".\"t\" IS 'x';",
            string.Join("\n---\n", alters));
    }

    [TestMethod]
    public void ACheckMadeValidIsValidatedThenCommented()
    {
        var alters = Alters(Batch(
            "CREATE TABLE public.t (a int, CONSTRAINT c CHECK (a > 0) NOT VALID);",
            "CREATE TABLE public.t (a int, CONSTRAINT c CHECK (a > 0)); COMMENT ON CONSTRAINT c ON public.t IS 'x';"));

        CollectionAssert.Contains(alters.ToArray(), "ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"c\";\nCOMMENT ON CONSTRAINT \"c\" ON \"public\".\"t\" IS 'x';", string.Join("\n---\n", alters));
    }
}

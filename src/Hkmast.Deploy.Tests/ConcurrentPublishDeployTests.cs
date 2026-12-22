// G-459 (package P5)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-271: what <c>publish --concurrently</c> moves after the commit and what it keeps in the transaction, with the statements, names and descriptions of each step:
/// materialized views, keys a foreign key relies on (in this publish or in the database, in another schema too), partitions in other schemas and of other tables, the
/// columns a change makes an index wait for, and the key steps of primary keys and unique constraints.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ConcurrentPublishDeployTests
{
    private const string Table = "CREATE TABLE public.t (id integer NOT NULL, email text, v integer);\n";

    [TestMethod]
    public void TheBatchTheDatabaseAndItsRelationsAreRequired()
    {
        var live = Build(Table);
        var batch = Generate(live, live);
        var relations = new HashSet<(string, string)>();

        Assert.AreEqual("batch", Assert.ThrowsExactly<ArgumentNullException>(() => ConcurrentPublishPlan.Create(null!, live, 18, relations)).ParamName);
        Assert.AreEqual("liveModel", Assert.ThrowsExactly<ArgumentNullException>(() => ConcurrentPublishPlan.Create(batch, null!, 18, relations)).ParamName);
        Assert.AreEqual("existingRelations", Assert.ThrowsExactly<ArgumentNullException>(() => ConcurrentPublishPlan.Create(batch, live, 18, null!)).ParamName);
    }

    // ── Materialized views ──────────────────────────────────────────────────────

    private const string View = "CREATE TABLE public.t (id integer, v integer);\nCREATE MATERIALIZED VIEW public.mv AS SELECT id, v FROM public.t;\n";

    [TestMethod]
    public void ANewIndexOnAMaterializedViewTheDatabaseHasIsBuiltConcurrently()
        => CollectionAssert.AreEqual(
            new[] { "CREATE INDEX CONCURRENTLY \"mv_v\" ON \"public\".\"mv\" USING btree (\"v\");" },
            AfterCommitSql(Plan(View, View + "CREATE INDEX mv_v ON public.mv (v);")));

    [TestMethod]
    public void AnIndexOnAMaterializedViewThePublishDropsAndCreatesStaysInTheTransaction()
    {
        var changed = View.Replace("SELECT id, v FROM", "SELECT id, v, 1 AS w FROM", StringComparison.Ordinal);
        var plan = Plan(View + "CREATE INDEX mv_v ON public.mv (v);", changed + "CREATE INDEX mv_v ON public.mv (v);");

        Assert.IsEmpty(plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
        StringAssert.Contains(TransactionalSql(plan), "CREATE INDEX \"mv_v\" ON \"public\".\"mv\"");
    }

    // ── What a foreign key relies on ───────────────────────────────────────────

    private const string TwoSchemas = "CREATE SCHEMA a;\nCREATE SCHEMA b;\n";

    [TestMethod]
    public void AKeyThatANewForeignKeyInAnotherSchemaReferencesStaysInTheTransaction()
    {
        const string Tables = TwoSchemas + "CREATE TABLE b.r (id integer NOT NULL);\nCREATE TABLE a.t (r_id integer);\n";
        var plan = Plan(Tables, Tables + "ALTER TABLE b.r ADD CONSTRAINT r_pkey PRIMARY KEY (id);\nALTER TABLE a.t ADD CONSTRAINT t_fk FOREIGN KEY (r_id) REFERENCES b.r (id);");

        StringAssert.Contains(TransactionalSql(plan), "ADD CONSTRAINT \"r_pkey\"\nPRIMARY KEY (\"id\");");
        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"a\".\"t\" VALIDATE CONSTRAINT \"t_fk\";" }, AfterCommitSql(plan));
    }

    private const string Referenced = "CREATE TABLE public.r (id integer NOT NULL, code text, v integer);\nCREATE TABLE public.o (r_code text);\n";
    private const string CodeKey = "CREATE UNIQUE INDEX r_code_key ON public.r (code);\n";
    private const string CodeFk = "ALTER TABLE public.o ADD CONSTRAINT o_fk FOREIGN KEY (r_code) REFERENCES public.r (code);\n";

    [TestMethod]
    public void ANewUniqueIndexThatANewForeignKeyReliesOnStaysInTheTransaction()
    {
        var plan = Plan(Referenced, Referenced + CodeKey + CodeFk);

        StringAssert.Contains(TransactionalSql(plan), "CREATE UNIQUE INDEX \"r_code_key\" ON \"public\".\"r\"");
        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"public\".\"o\" VALIDATE CONSTRAINT \"o_fk\";" }, AfterCommitSql(plan));
    }

    [TestMethod]
    public void ANewUniqueIndexNoForeignKeyReliesOnIsBuiltConcurrently()
        => CollectionAssert.AreEqual(
            new[] { "CREATE UNIQUE INDEX CONCURRENTLY \"r_code_key\" ON \"public\".\"r\" USING btree (\"code\");" },
            AfterCommitSql(Plan(Referenced, Referenced + CodeKey)));

    [TestMethod]
    public void AChangedUniqueIndexThatAForeignKeyInAnotherSchemaReliesOnStaysInTheTransaction()
    {
        const string Tables = TwoSchemas + "CREATE TABLE b.r (id integer NOT NULL, code text);\nCREATE TABLE a.o (r_code text);\n";
        const string Fk = "ALTER TABLE a.o ADD CONSTRAINT o_fk FOREIGN KEY (r_code) REFERENCES b.r (code);\n";
        var plan = Plan(Tables + "CREATE UNIQUE INDEX r_code_key ON b.r (code);\n" + Fk, Tables + "CREATE UNIQUE INDEX r_code_key ON b.r (code) INCLUDE (id);\n" + Fk);

        // The foreign key is dropped with the index and added again, which is validated after the commit.
        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"a\".\"o\" VALIDATE CONSTRAINT \"o_fk\";" }, AfterCommitSql(plan));
        StringAssert.Contains(TransactionalSql(plan), "CREATE UNIQUE INDEX \"r_code_key\" ON \"b\".\"r\"");
    }

    [TestMethod]
    public void AnyChangedUniqueIndexOnATableAForeignKeyInAnotherSchemaReferencesStaysInTheTransaction()
    {
        // The foreign key relies on the primary key, not on this index, so it is not added again; the index still cannot be missing for a moment.
        const string Tables = TwoSchemas + "CREATE TABLE b.r (id integer PRIMARY KEY, code text);\nCREATE TABLE a.o (r_id integer REFERENCES b.r (id));\n";
        var plan = Plan(Tables + "CREATE UNIQUE INDEX r_code_key ON b.r (code);\n", Tables + "CREATE UNIQUE INDEX r_code_key ON b.r (code) INCLUDE (id);\n");

        Assert.IsEmpty(plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
        StringAssert.Contains(TransactionalSql(plan), "CREATE UNIQUE INDEX \"r_code_key\" ON \"b\".\"r\"");
    }

    [TestMethod]
    public void AChangedPlainIndexOnATableAForeignKeyReferencesIsSwappedIn()
    {
        var plan = Plan(Referenced + CodeKey + CodeFk + "CREATE INDEX r_v ON public.r (v);", Referenced + CodeKey + CodeFk + "CREATE INDEX r_v ON public.r (v DESC);");

        Assert.HasCount(3, plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
        StringAssert.StartsWith(plan.AfterCommit[0].Sql, "CREATE INDEX CONCURRENTLY \"r_v_hkmast_new\"");
    }

    [TestMethod]
    public void AChangedUniqueIndexNoForeignKeyReliesOnIsSwappedIn()
    {
        var plan = Plan(Referenced + CodeKey, Referenced + CodeKey.Replace("(code);", "(code) INCLUDE (id);", StringComparison.Ordinal));

        Assert.HasCount(3, plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
        StringAssert.StartsWith(plan.AfterCommit[0].Sql, "CREATE UNIQUE INDEX CONCURRENTLY \"r_code_key_hkmast_new\"");
    }

    // ── The same on a partitioned table ─────────────────────────────────────────

    private const string Partitioned = """
        CREATE TABLE public.p (id integer NOT NULL, v integer) PARTITION BY RANGE (id);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (100);
        CREATE TABLE public.o (p_id integer);

        """;

    private const string IdKey = "CREATE UNIQUE INDEX p_id_key ON public.p (id);\n";
    private const string IdFk = "ALTER TABLE public.o ADD CONSTRAINT o_fk FOREIGN KEY (p_id) REFERENCES public.p (id);\n";

    [TestMethod]
    public void ANewUniqueIndexOnAPartitionedTableThatANewForeignKeyReliesOnIsCreatedWhole()
    {
        var plan = Plan(Partitioned, Partitioned + IdKey + IdFk);

        StringAssert.Contains(TransactionalSql(plan), "CREATE UNIQUE INDEX \"p_id_key\" ON \"public\".\"p\" USING btree");
        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"public\".\"o\" VALIDATE CONSTRAINT \"o_fk\";" }, AfterCommitSql(plan));
    }

    [TestMethod]
    public void ANewUniqueIndexOnAPartitionedTableNoForeignKeyReliesOnIsMadeOnOnly()
    {
        var plan = Plan(Partitioned, Partitioned + IdKey);

        StringAssert.Contains(TransactionalSql(plan), "CREATE UNIQUE INDEX \"p_id_key\" ON ONLY \"public\".\"p\"");
        Assert.HasCount(2, plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
    }

    [TestMethod]
    public void AChangedUniqueIndexOnAPartitionedTableThatAForeignKeyReliesOnIsCreatedWhole()
    {
        var plan = Plan(Partitioned + IdKey + IdFk, Partitioned + IdKey.Replace("(id);", "(id) INCLUDE (v);", StringComparison.Ordinal) + IdFk);

        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"public\".\"o\" VALIDATE CONSTRAINT \"o_fk\";" }, AfterCommitSql(plan));
        StringAssert.Contains(TransactionalSql(plan), "CREATE UNIQUE INDEX \"p_id_key\" ON \"public\".\"p\" USING btree");
    }

    [TestMethod]
    public void AChangedUniqueIndexOnAPartitionedTableNoForeignKeyReliesOnIsMadeOnOnly()
    {
        var plan = Plan(Partitioned + IdKey, Partitioned + IdKey.Replace("(id);", "(id) INCLUDE (v);", StringComparison.Ordinal));

        StringAssert.Contains(TransactionalSql(plan), "CREATE UNIQUE INDEX \"p_id_key\" ON ONLY \"public\".\"p\"");
    }

    [TestMethod]
    public void AChangedPlainIndexOnAPartitionedTableAForeignKeyReferencesIsMadeOnOnly()
    {
        var plan = Plan(Partitioned + IdKey + IdFk + "CREATE INDEX p_v ON public.p (v);", Partitioned + IdKey + IdFk + "CREATE INDEX p_v ON public.p (v DESC);");

        StringAssert.Contains(TransactionalSql(plan), "CREATE INDEX \"p_v\" ON ONLY \"public\".\"p\"");
        Assert.HasCount(2, plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
    }

    [TestMethod]
    public void AWholeUniqueIndexThatANewForeignKeyReliesOnAdoptsAnEquivalentPartitionIndex_SoThatOneIsDroppedFirst()
    {
        var plan = Plan(Partitioned + "CREATE UNIQUE INDEX p1_x ON public.p1 (id);\n", Partitioned + IdKey + IdFk + "CREATE UNIQUE INDEX p1_x ON public.p1 (id);\n");

        StringAssert.Contains(TransactionalSql(plan), "DROP INDEX \"public\".\"p1_x\";");
        CollectionAssert.AreEqual(
            new[] { "CREATE UNIQUE INDEX CONCURRENTLY \"p1_x\" ON \"public\".\"p1\" USING btree (\"id\");", "ALTER TABLE \"public\".\"o\" VALIDATE CONSTRAINT \"o_fk\";" },
            AfterCommitSql(plan));
    }

    [TestMethod]
    public void AWholeUniqueIndexThatANewForeignKeyReliesOnAdoptsAChangedEquivalentPartitionIndex_SoItsDropStaysInTheTransaction()
    {
        var plan = Plan(
            Partitioned + "CREATE UNIQUE INDEX p1_x ON public.p1 (id) WHERE id > 5;\n",
            Partitioned + IdKey + IdFk + "CREATE UNIQUE INDEX p1_x ON public.p1 (id);\n");

        StringAssert.Contains(TransactionalSql(plan), "DROP INDEX \"public\".\"p1_x\";");
        StringAssert.Contains(TransactionalSql(plan), "CREATE UNIQUE INDEX \"p_id_key\" ON \"public\".\"p\" USING btree (\"id\");");
        Assert.DoesNotContain("_hkmast_new", string.Join("\n", AfterCommitSql(plan)));
    }

    // ── Constraints ────────────────────────────────────────────────────────────

    [TestMethod]
    public void BeforePostgreSql18AForeignKeyOnAPlainTableIsStillValidatedAfter()
    {
        const string Ref = "CREATE TABLE public.r (id integer PRIMARY KEY);\n";
        var plan = Plan(Ref + Table, Ref + Table + "ALTER TABLE public.t ADD CONSTRAINT t_v_fk FOREIGN KEY (v) REFERENCES public.r (id);", serverMajorVersion: 17);

        CollectionAssert.AreEqual(new[] { "ALTER TABLE \"public\".\"t\" VALIDATE CONSTRAINT \"t_v_fk\";" }, AfterCommitSql(plan));
    }

    [TestMethod]
    public void TheConstraintsOfANewTableStayInTheTransactionAsWritten()
    {
        var plan = Plan(string.Empty, "CREATE TABLE public.r (id integer PRIMARY KEY);\nCREATE TABLE public.t (r_id integer);\nALTER TABLE public.t ADD CONSTRAINT t_fk FOREIGN KEY (r_id) REFERENCES public.r (id);\nALTER TABLE public.t ADD CONSTRAINT t_check CHECK (r_id > 0);");

        Assert.IsEmpty(plan.AfterCommit);
        Assert.DoesNotContain("NOT VALID", TransactionalSql(plan));
    }

    [TestMethod]
    public void ANewUniqueConstraintIsBuiltConcurrentlyWhileAnotherConstraintIsDropped()
    {
        var plan = Plan(Table + "ALTER TABLE public.t ADD CONSTRAINT t_v_check CHECK (v > 0);", Table + "ALTER TABLE public.t ADD CONSTRAINT t_email_key UNIQUE (email);");

        Assert.HasCount(2, plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
        StringAssert.Contains(TransactionalSql(plan), "DROP CONSTRAINT \"t_v_check\"");
    }

    [TestMethod]
    public void AChangedUniqueConstraintStaysInTheTransaction()
    {
        var plan = Plan(Table + "ALTER TABLE public.t ADD CONSTRAINT t_email_key UNIQUE (email);", Table + "ALTER TABLE public.t ADD CONSTRAINT t_email_key UNIQUE (email, v);");

        Assert.IsEmpty(plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
        StringAssert.Contains(TransactionalSql(plan), "UNIQUE (\"email\", \"v\")");
    }

    [TestMethod]
    public void APrimaryKeyOnANullableColumnAmongNotNullOnesStaysInTheTransaction()
        => Assert.IsEmpty(Plan(Table, Table + "ALTER TABLE public.t ADD CONSTRAINT t_pkey PRIMARY KEY (id, v);").AfterCommit);

    [TestMethod]
    public void APrimaryKeyIsBuiltAsItsIndexAndAddedUsingIt()
    {
        var plan = Plan(Table, Table + "ALTER TABLE public.t ADD CONSTRAINT t_pkey PRIMARY KEY (id);");

        CollectionAssert.AreEqual(
            new[]
            {
                "CREATE UNIQUE INDEX CONCURRENTLY \"t_pkey\" ON \"public\".\"t\" (\"id\");",
                "ALTER TABLE \"public\".\"t\" ADD CONSTRAINT \"t_pkey\" PRIMARY KEY USING INDEX \"t_pkey\";",
            },
            AfterCommitSql(plan));
        Assert.AreEqual("build the index of primary key t_pkey on public.t concurrently", plan.AfterCommit[0].Description);
        Assert.AreEqual("add primary key t_pkey using its index", plan.AfterCommit[1].Description);
        Assert.IsFalse(plan.AfterCommit[0].CleanupDropsFinished);
        Assert.IsTrue(plan.AfterCommit[1].CleanupDropsFinished, "The index was finished by the step before.");
        Assert.AreEqual("DROP INDEX CONCURRENTLY IF EXISTS \"public\".\"t_pkey\";", plan.AfterCommit[1].CleanupSql);
    }

    [TestMethod]
    public void AUniqueConstraintKeepsItsColumnsNullsNotDistinctAndDeferrableAsWritten()
    {
        var plan = Plan(Table, Table + "ALTER TABLE public.t ADD CONSTRAINT t_ev_key UNIQUE NULLS NOT DISTINCT (email, v) DEFERRABLE;");

        CollectionAssert.AreEqual(
            new[]
            {
                "CREATE UNIQUE INDEX CONCURRENTLY \"t_ev_key\" ON \"public\".\"t\" (\"email\", \"v\") NULLS NOT DISTINCT;",
                "ALTER TABLE \"public\".\"t\" ADD CONSTRAINT \"t_ev_key\" UNIQUE USING INDEX \"t_ev_key\" DEFERRABLE INITIALLY IMMEDIATE;",
            },
            AfterCommitSql(plan));
        Assert.AreEqual("build the index of unique constraint t_ev_key on public.t concurrently", plan.AfterCommit[0].Description);
        Assert.AreEqual("add unique constraint t_ev_key using its index", plan.AfterCommit[1].Description);
    }

    [TestMethod]
    public void AKeysClusteringAndReplicaIdentityFollowIt()
    {
        var plan = Plan(Table, Table + "ALTER TABLE public.t ADD CONSTRAINT t_id_key UNIQUE (id);\nALTER TABLE public.t CLUSTER ON t_id_key;\nALTER TABLE public.t REPLICA IDENTITY USING INDEX t_id_key;");

        var sql = AfterCommitSql(plan);
        Assert.HasCount(4, sql, string.Join("\n", sql));
        StringAssert.Contains(sql[2], "CLUSTER ON \"t_id_key\"");
        StringAssert.Contains(sql[3], "REPLICA IDENTITY USING INDEX \"t_id_key\"");
        Assert.AreEqual("cluster public.t on t_id_key", plan.AfterCommit[2].Description);
        Assert.AreEqual("set the replica identity of public.t to t_id_key", plan.AfterCommit[3].Description);
    }

    [TestMethod]
    public void TheFinishedIndexOfAPrimaryKeyIsUsedByIt()
        => CollectionAssert.AreEqual(
            new[] { "ALTER TABLE \"public\".\"t\" ADD CONSTRAINT \"t_pkey\" PRIMARY KEY USING INDEX \"t_pkey\";" },
            AfterCommitSql(Plan(Table + "CREATE UNIQUE INDEX t_pkey ON public.t (id);", Table + "ALTER TABLE public.t ADD CONSTRAINT t_pkey PRIMARY KEY (id);")));

    [TestMethod]
    [DataRow("CREATE UNIQUE INDEX t_ev_key ON public.t (email, v DESC);", DisplayName = "one column descending")]
    [DataRow("CREATE UNIQUE INDEX t_ev_key ON public.t (email, v NULLS FIRST);", DisplayName = "one column nulls first")]
    public void AnIndexWithAKeysNameThatSaysMoreAboutAColumnIsBuiltAgain(string index)
    {
        var plan = Plan(Table + index, Table + "ALTER TABLE public.t ADD CONSTRAINT t_ev_key UNIQUE (email, v);");

        StringAssert.StartsWith(plan.AfterCommit[0].Sql, "CREATE UNIQUE INDEX CONCURRENTLY \"t_ev_key\"");
    }

    [TestMethod]
    public void AValidationStepSaysWhatItValidates()
    {
        var plan = Plan(TwoSchemas + "CREATE TABLE a.t (v integer);", TwoSchemas + "CREATE TABLE a.t (v integer);\nALTER TABLE a.t ADD CONSTRAINT t_v_check CHECK (v > 0);");

        Assert.AreEqual("validate constraint t_v_check on a.t", plan.AfterCommit.Single().Description);
    }

    // ── Index steps and their descriptions ─────────────────────────────────────

    private const string AppTable = "CREATE SCHEMA app;\nCREATE TABLE app.t (id integer NOT NULL, v integer);\n";

    [TestMethod]
    public void ANewIndexsStepsSayWhatTheyDo_WithItsCommentAndClustering()
    {
        var plan = Plan(AppTable, AppTable + "CREATE INDEX t_v ON app.t (v);\nCOMMENT ON INDEX app.t_v IS 'by v';\nALTER TABLE app.t CLUSTER ON t_v;");

        CollectionAssert.AreEqual(
            new[] { "build index app.t_v concurrently", "comment on index app.t_v", "cluster app.t on t_v" },
            plan.AfterCommit.Select(static step => step.Description).ToArray());
        StringAssert.Contains(plan.AfterCommit[2].Sql, "CLUSTER ON \"t_v\"");
    }

    [TestMethod]
    public void ANewUniqueIndexCanBeTheReplicaIdentity()
    {
        var plan = Plan(AppTable, AppTable + "CREATE UNIQUE INDEX t_id_key ON app.t (id);\nALTER TABLE app.t REPLICA IDENTITY USING INDEX t_id_key;");

        Assert.HasCount(2, plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
        StringAssert.Contains(plan.AfterCommit[1].Sql, "REPLICA IDENTITY USING INDEX \"t_id_key\"");
        Assert.AreEqual("set the replica identity of app.t to t_id_key", plan.AfterCommit[1].Description);
    }

    [TestMethod]
    public void AChangedIndexsStepsSayWhatTheyDo_AndItsCommentIsSetAgain()
    {
        var plan = Plan(AppTable + "CREATE INDEX t_v ON app.t (v);", AppTable + "CREATE INDEX t_v ON app.t (v DESC);\nCOMMENT ON INDEX app.t_v IS 'by v';");

        CollectionAssert.AreEqual(
            new[]
            {
                "build the new app.t_v concurrently, as t_v_hkmast_new",
                "drop the old app.t_v concurrently",
                "rename t_v_hkmast_new to t_v",
                "comment on index app.t_v",
            },
            plan.AfterCommit.Select(static step => step.Description).ToArray());
        Assert.AreEqual("COMMENT ON INDEX \"app\".\"t_v\" IS 'by v';", plan.AfterCommit[3].Sql);
    }

    [TestMethod]
    public void AnIndexATableCopiedWithLikeGetsStaysInTheTransaction()
    {
        var plan = Plan(
            "CREATE TABLE public.src (id integer, v integer);\nCREATE TABLE public.cp (LIKE public.src INCLUDING INDEXES);\n",
            "CREATE TABLE public.src (id integer, v integer);\nCREATE INDEX src_v ON public.src (v);\nCREATE TABLE public.cp (LIKE public.src INCLUDING INDEXES);\n");

        StringAssert.Contains(TransactionalSql(plan), "CREATE INDEX \"cp_v_idx\" ON \"public\".\"cp\"");
        CollectionAssert.AreEqual(new[] { "CREATE INDEX CONCURRENTLY \"src_v\" ON \"public\".\"src\" USING btree (\"v\");" }, AfterCommitSql(plan));
    }

    [TestMethod]
    public void AnIndexNameWithAQuoteIsQuoted()
        => Assert.AreEqual(
            "DROP INDEX CONCURRENTLY IF EXISTS \"public\".\"t\"\"v\";",
            Plan(Table, Table + "CREATE INDEX \"t\"\"v\" ON public.t (v);").AfterCommit[0].CleanupSql);

    [TestMethod]
    public void AnIndexOnANewTableNamedAsOneInAnotherSchemaStaysInTheTransaction()
    {
        const string Tables = TwoSchemas + "CREATE TABLE a.t (v integer);\n";
        var plan = Plan(Tables, Tables + "CREATE TABLE b.t (v integer);\nCREATE INDEX t_v ON b.t (v);");

        Assert.IsEmpty(plan.AfterCommit);
    }

    // ── Partitions ─────────────────────────────────────────────────────────────

    [TestMethod]
    public void ThePartitionStepsSayWhatTheyDo()
    {
        var plan = Plan(Partitioned, Partitioned + "CREATE INDEX p_v ON public.p (v);");

        CollectionAssert.AreEqual(
            new[] { "build index public.p1_v_idx on partition public.p1 concurrently", "attach public.p1_v_idx to public.p_v" },
            plan.AfterCommit.Select(static step => step.Description).ToArray());
    }

    [TestMethod]
    public void APartitionInAnotherSchemaGetsItsIndexNamedInItsSchema()
    {
        const string Tables = """
            CREATE SCHEMA a;
            CREATE SCHEMA b;
            CREATE TABLE public.p (id integer NOT NULL, v integer) PARTITION BY RANGE (id);
            CREATE TABLE b.z1 PARTITION OF public.p FOR VALUES FROM (0) TO (100);
            CREATE TABLE a.z2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);

            """;
        var plan = Plan(
            Tables,
            Tables + "CREATE TABLE b.z3 PARTITION OF public.p FOR VALUES FROM (200) TO (300);\nCREATE INDEX p_v ON public.p (v);",
            existing: [("b", "z1_v_idx"), ("b", "z3_v_idx"), ("public", "z2_v_idx")]);

        // Ordered by schema, then name; a name the partition's own schema has is not taken.
        CollectionAssert.AreEqual(
            new[]
            {
                "CREATE INDEX CONCURRENTLY \"z2_v_idx\" ON \"a\".\"z2\" USING btree (\"v\");",
                "ALTER INDEX \"public\".\"p_v\" ATTACH PARTITION \"a\".\"z2_v_idx\";",
                "CREATE INDEX CONCURRENTLY \"z1_v_idx1\" ON \"b\".\"z1\" USING btree (\"v\");",
                "ALTER INDEX \"public\".\"p_v\" ATTACH PARTITION \"b\".\"z1_v_idx1\";",
            },
            AfterCommitSql(plan));
        StringAssert.Contains(TransactionalSql(plan), "CREATE INDEX IF NOT EXISTS \"z3_v_idx1\" ON \"b\".\"z3\"");
        StringAssert.Contains(TransactionalSql(plan), "ALTER INDEX \"public\".\"p_v\" ATTACH PARTITION \"b\".\"z3_v_idx1\";");
    }

    [TestMethod]
    public void OnlyTheIndexedTablesPartitionsGetItsIndex()
    {
        const string Tables = Partitioned + """
            CREATE TABLE public.q (id integer NOT NULL, v integer) PARTITION BY RANGE (id);
            CREATE TABLE public.q1 PARTITION OF public.q FOR VALUES FROM (0) TO (100);

            """;
        var plan = Plan(Tables, Tables + "CREATE TABLE public.q2 PARTITION OF public.q FOR VALUES FROM (100) TO (200);\nCREATE INDEX p_v ON public.p (v);");

        Assert.DoesNotContain("\"q", string.Join("\n", AfterCommitSql(plan)));
        Assert.DoesNotContain("ATTACH PARTITION \"public\".\"q", TransactionalSql(plan));
        Assert.HasCount(2, plan.AfterCommit);
    }

    [TestMethod]
    public void ANewSubPartitionedPartitionKeepsTheIndexInTheTransaction()
    {
        var plan = Plan(Partitioned, Partitioned + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200) PARTITION BY RANGE (v);\nCREATE INDEX p_v ON public.p (v);");

        Assert.IsEmpty(plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
        Assert.DoesNotContain("ON ONLY", TransactionalSql(plan));
    }

    [TestMethod]
    public void TwoIndexesOnTheSameColumnGiveEachPartitionTwoNames()
    {
        var plan = Plan(Partitioned, Partitioned + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);\nCREATE INDEX p_v ON public.p (v);\nCREATE INDEX p_v2 ON public.p (v) WHERE v > 0;");

        var afterCommit = string.Join("\n", AfterCommitSql(plan));
        StringAssert.Contains(afterCommit, "\"p1_v_idx\" ON");
        StringAssert.Contains(afterCommit, "\"p1_v_idx1\" ON");
        StringAssert.Contains(TransactionalSql(plan), "\"p2_v_idx\" ON");
        StringAssert.Contains(TransactionalSql(plan), "\"p2_v_idx1\" ON");
    }

    // ── What a change to the table holds back ──────────────────────────────────

    private const string Indexed = "CREATE TABLE public.t (id integer NOT NULL, email text, v integer);\n";

    [TestMethod]
    [DataRow("CREATE INDEX t_x ON public.t (id, lower(email));", "CREATE INDEX t_x ON public.t (id DESC, lower(email));", DisplayName = "an expression")]
    [DataRow("CREATE INDEX t_x ON public.t (id) WHERE email IS NOT NULL;", "CREATE INDEX t_x ON public.t (id DESC) WHERE email IS NOT NULL;", DisplayName = "a predicate")]
    [DataRow("CREATE INDEX t_x ON public.t (id, v);", "CREATE INDEX t_x ON public.t (id DESC, v);", DisplayName = "one of its columns")]
    [DataRow("CREATE INDEX t_x ON public.t (id) INCLUDE (v);", "CREATE INDEX t_x ON public.t (id DESC) INCLUDE (v);", DisplayName = "an included column")]
    public void AChangedIndexThatMayUseAColumnWhoseTypeChangesStaysInTheTransaction(string before, string after)
    {
        var plan = Plan(Indexed + before, Indexed.Replace("v integer", "v bigint", StringComparison.Ordinal) + after);

        Assert.IsEmpty(plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
    }

    [TestMethod]
    public void AChangedIndexOnAColumnWhoseCollationChangesStaysInTheTransaction()
    {
        var plan = Plan(Indexed + "CREATE INDEX t_e ON public.t (email);", Indexed.Replace("email text", "email text COLLATE \"C\"", StringComparison.Ordinal) + "CREATE INDEX t_e ON public.t (email DESC);");

        Assert.IsEmpty(plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
    }

    [TestMethod]
    public void AChangedIndexIsSwappedInWhenAnotherColumnIsDropped()
    {
        var plan = Plan(Indexed + "CREATE INDEX t_i ON public.t (id);", "CREATE TABLE public.t (id integer NOT NULL, email text);\nCREATE INDEX t_i ON public.t (id DESC);");

        Assert.HasCount(3, plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
    }

    // ── Keys added with an index of the table's ────────────────────────────────

    [TestMethod]
    [DataRow("CREATE UNIQUE INDEX t_email_idx ON public.t (email);\n", "ALTER TABLE public.t ADD CONSTRAINT t_email_idx UNIQUE USING INDEX t_email_idx;", DisplayName = "a unique constraint")]
    [DataRow("CREATE UNIQUE INDEX t_id_idx ON public.t (id);\n", "ALTER TABLE public.t ADD CONSTRAINT t_id_idx PRIMARY KEY USING INDEX t_id_idx;", DisplayName = "a primary key")]
    public void AKeyAddedUsingAnIndexTheTableHasStaysInTheTransaction(string index, string key)
    {
        var plan = Plan(Table + index, Table + index + key);

        Assert.IsEmpty(plan.AfterCommit, string.Join("\n", AfterCommitSql(plan)));
    }

    // ── A partitioned index an earlier run left unfinished (G-452) ─────────────

    private const string FourPartitions = """
        CREATE TABLE public.p (id integer NOT NULL, v integer) PARTITION BY RANGE (id);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (100);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);
        CREATE TABLE public.p3 PARTITION OF public.p FOR VALUES FROM (200) TO (300);

        """;

    [TestMethod]
    public void APartitionWhoseIndexThisPublishAttachesIsNotGivenAnother()
    {
        var plan = Plan(
            FourPartitions + "CREATE INDEX p_v ON ONLY public.p (v);\nCREATE INDEX p1_v ON public.p1 (v);\n",
            FourPartitions + "CREATE INDEX p_v ON public.p (v);\nCREATE INDEX p1_v ON public.p1 (v);\nALTER INDEX public.p_v ATTACH PARTITION public.p1_v;\n",
            existing: [("public", "p_v"), ("public", "p1_v")]);

        var afterCommit = string.Join("\n", AfterCommitSql(plan));
        Assert.DoesNotContain("\"public\".\"p1\"", afterCommit);
        StringAssert.Contains(afterCommit, "ON \"public\".\"p2\"");
        StringAssert.Contains(afterCommit, "ON \"public\".\"p3\"");
    }

    [TestMethod]
    public void APartitionWithAnIndexTheProjectDeclaresIsNotGivenAnother()
    {
        var plan = Plan(
            FourPartitions + "CREATE INDEX p_v ON ONLY public.p (v);\n",
            FourPartitions + "CREATE INDEX p_v ON public.p (v);\nCREATE INDEX p2_custom ON public.p2 (v);\nALTER INDEX public.p_v ATTACH PARTITION public.p2_custom;\n",
            existing: [("public", "p_v")]);

        var afterCommit = string.Join("\n", AfterCommitSql(plan));
        Assert.DoesNotContain("p2_v_idx", afterCommit);
        StringAssert.Contains(afterCommit, "\"p2_custom\"");
    }

    [TestMethod]
    public void AFinishedPartitionIndexOnAColumnWhoseTypeChangesIsBuiltAgain()
    {
        var plan = Plan(
            FourPartitions + "CREATE INDEX p_v ON ONLY public.p (v);\nCREATE INDEX p2_v_idx ON public.p2 (v);\n",
            FourPartitions.Replace("v integer", "v bigint", StringComparison.Ordinal) + "CREATE INDEX p_v ON public.p (v);\n",
            existing: [("public", "p_v"), ("public", "p2_v_idx")]);

        Assert.DoesNotContain("ATTACH PARTITION \"public\".\"p2_v_idx\";", string.Join("\n", AfterCommitSql(plan)) + TransactionalSql(plan));
    }

    [TestMethod]
    public void AFinishedPartitionIndexOnAColumnWhoseCollationChangesIsBuiltAgain()
    {
        const string Tables = """
            CREATE TABLE public.p (id integer NOT NULL, v text) PARTITION BY RANGE (id);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (100);
            CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);

            """;
        var plan = Plan(
            Tables + "CREATE INDEX p_v ON ONLY public.p (v);\nCREATE INDEX p2_v_idx ON public.p2 (v);\n",
            Tables.Replace("v text", "v text COLLATE \"C\"", StringComparison.Ordinal) + "CREATE INDEX p_v ON public.p (v);\n",
            existing: [("public", "p_v"), ("public", "p2_v_idx")]);

        StringAssert.Contains(TransactionalSql(plan), "DROP INDEX \"public\".\"p2_v_idx\";");
        Assert.DoesNotContain("ATTACH PARTITION \"public\".\"p2_v_idx\";", string.Join("\n", AfterCommitSql(plan)));
    }

    [TestMethod]
    public void AFinishedPartitionIndexWhosePredicatesColumnChangesIsBuiltAgain()
    {
        const string Tables = """
            CREATE TABLE public.p (id integer NOT NULL, v text) PARTITION BY RANGE (id);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (100);
            CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);

            """;
        var plan = Plan(
            Tables + "CREATE INDEX p_v ON ONLY public.p (id) WHERE v > 'a';\nCREATE INDEX p2_v_idx ON public.p2 (id) WHERE v > 'a';\n",
            Tables.Replace("v text", "v varchar(10)", StringComparison.Ordinal) + "CREATE INDEX p_v ON public.p (id) WHERE v > 'a';\n");

        StringAssert.Contains(TransactionalSql(plan), "DROP INDEX \"public\".\"p2_v_idx\";");
        StringAssert.Contains(string.Join("\n", AfterCommitSql(plan)), "CREATE INDEX CONCURRENTLY \"p2_id_idx\" ON \"public\".\"p2\"");
    }

    // ── An index a whole parent created in the transaction would adopt (G-422) ─

    private const string SubPartitioned = """
        CREATE TABLE public.p (a integer) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (1) TO (100) PARTITION BY RANGE (a);
        CREATE TABLE public.p1_1 PARTITION OF public.p1 FOR VALUES FROM (1) TO (10);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);

        """;

    [TestMethod]
    public void AnEquivalentLeafIndexIsDroppedInTheTransactionWhenAnyNewWholeParentWouldAdoptIt()
    {
        const string Leaf = "CREATE INDEX p2_extra ON public.p2 (a);\n";
        var plan = Plan(SubPartitioned + OtherSubPartitioned + Leaf, SubPartitioned + OtherSubPartitioned + "CREATE INDEX p_idx ON public.p (a);\nCREATE INDEX q_idx ON public.q (a);\n" + Leaf);

        StringAssert.Contains(TransactionalSql(plan), "DROP INDEX \"public\".\"p2_extra\"");
        Assert.DoesNotContain("_hkmast_new", string.Join("\n", AfterCommitSql(plan)));
    }

    [TestMethod]
    public void ALeafIndexAtAnyDepthInAnotherSchemaIsDroppedInTheTransactionWhenItsTopParentWouldAdoptIt()
    {
        const string Tables = """
            CREATE SCHEMA b;
            CREATE TABLE public.p (a integer) PARTITION BY RANGE (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (1) TO (100) PARTITION BY RANGE (a);
            CREATE TABLE b.p1_1 PARTITION OF public.p1 FOR VALUES FROM (1) TO (10);

            """;
        const string Leaf = "CREATE INDEX p1_1_extra ON b.p1_1 (a);\n";
        var plan = Plan(Tables + Leaf, Tables + "CREATE INDEX p_idx ON public.p (a);\n" + Leaf);

        StringAssert.Contains(TransactionalSql(plan), "DROP INDEX \"b\".\"p1_1_extra\"");
        Assert.DoesNotContain("_hkmast_new", string.Join("\n", AfterCommitSql(plan)));
    }

    private const string OtherSubPartitioned = """
        CREATE TABLE public.q (a integer) PARTITION BY RANGE (a);
        CREATE TABLE public.q1 PARTITION OF public.q FOR VALUES FROM (1) TO (100) PARTITION BY RANGE (a);
        CREATE TABLE public.q1_1 PARTITION OF public.q1 FOR VALUES FROM (1) TO (10);

        """;

    [TestMethod]
    public void ALeafIndexInAnotherSchemaThanItsParentIsDroppedInTheTransactionWhenTheParentWouldAdoptIt()
    {
        const string Tables = """
            CREATE SCHEMA b;
            CREATE TABLE public.p (a integer) PARTITION BY RANGE (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (1) TO (100) PARTITION BY RANGE (a);
            CREATE TABLE public.p1_1 PARTITION OF public.p1 FOR VALUES FROM (1) TO (10);
            CREATE TABLE b.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);

            """;
        const string Leaf = "CREATE INDEX p2_extra ON b.p2 (a);\n";
        var plan = Plan(Tables + Leaf, Tables + "CREATE INDEX p_idx ON public.p (a);\n" + Leaf);

        StringAssert.Contains(TransactionalSql(plan), "DROP INDEX \"b\".\"p2_extra\"");
        Assert.DoesNotContain("_hkmast_new", string.Join("\n", AfterCommitSql(plan)));
    }

    [TestMethod]
    public void AnEquivalentWholeIndexOnAnotherTableAdoptsNothingHere()
    {
        var plan = Plan(
            SubPartitioned + OtherSubPartitioned + "CREATE INDEX p2_x ON public.p2 (a) WHERE a > 150;\n",
            SubPartitioned + OtherSubPartitioned + "CREATE INDEX q_idx ON public.q (a);\nCREATE INDEX p2_x ON public.p2 (a);\n");

        StringAssert.Contains(string.Join("\n", AfterCommitSql(plan)), "DROP INDEX CONCURRENTLY \"public\".\"p2_x\";");
    }

    [TestMethod]
    public void AParentMadeOnOnlyAdoptsNothing_SoAChangedPartitionIndexIsSwappedIn()
    {
        var plan = Plan(
            Partitioned + "CREATE INDEX p1_x ON public.p1 (v) WHERE v > 0;\n",
            Partitioned + "CREATE INDEX p_v ON public.p (v);\nCREATE INDEX p1_x ON public.p1 (v);\n");

        StringAssert.Contains(TransactionalSql(plan), "ON ONLY \"public\".\"p\"");
        StringAssert.Contains(string.Join("\n", AfterCommitSql(plan)), "DROP INDEX CONCURRENTLY \"public\".\"p1_x\";");
    }

    // ── Partitions' indexes the project declares (G-414) ───────────────────────

    [TestMethod]
    public void ADeclaredIndexOnANewPartitionIsAttachedAsItIsCreatedUnderAnOnOnlyParent()
    {
        var plan = Plan(Partitioned, Partitioned + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);\nCREATE INDEX p_v ON ONLY public.p (v);\nCREATE INDEX p2_custom ON public.p2 (v);\nALTER INDEX public.p_v ATTACH PARTITION public.p2_custom;\n");

        var create = plan.Transactional.Operations.Single(static operation => operation.GenerateSql().Contains("CREATE INDEX \"p2_custom\"", StringComparison.Ordinal));
        StringAssert.Contains(create.GenerateSql(), "ATTACH PARTITION \"public\".\"p2_custom\"");
    }

    [TestMethod]
    public void ADeclaredIndexOnANewPartitionIsAttachedAsItIsCreatedUnderARival()
    {
        // G-423: two equivalent whole indexes are rivals, each made ON ONLY; the indexes the project declares are attached to them by name.
        const string Tables = """
            CREATE TABLE public.r (created_at integer, id integer) PARTITION BY LIST (id);
            CREATE TABLE public.r1 PARTITION OF public.r FOR VALUES IN (1);

            """;
        var plan = Plan(Tables, Tables + """
            CREATE TABLE public.r3 PARTITION OF public.r FOR VALUES IN (3);
            CREATE INDEX r_asc_desc ON public.r (created_at, id DESC);
            CREATE INDEX r_desc_desc ON public.r (created_at DESC, id DESC);
            CREATE INDEX r3_asc_desc ON public.r3 (created_at, id DESC);
            ALTER INDEX public.r_asc_desc ATTACH PARTITION public.r3_asc_desc;
            """);

        var create = plan.Transactional.Operations.Single(static operation => operation.GenerateSql().Contains("CREATE INDEX \"r3_asc_desc\"", StringComparison.Ordinal));
        StringAssert.Contains(create.GenerateSql(), "ATTACH PARTITION \"public\".\"r3_asc_desc\"");
    }

    [TestMethod]
    public void ADeclaredIndexOnANewPartitionIsAttachedToItsParentByItsName()
    {
        const string Tables = """
            CREATE SCHEMA "S";
            CREATE TABLE "S".p (id integer NOT NULL, v integer) PARTITION BY RANGE (id);
            CREATE TABLE "S".p1 PARTITION OF "S".p FOR VALUES FROM (0) TO (100);

            """;
        var plan = Plan(Tables, Tables + "CREATE TABLE \"S\".p2 PARTITION OF \"S\".p FOR VALUES FROM (100) TO (200);\nCREATE INDEX \"P_V\" ON ONLY \"S\".p (v);\nCREATE INDEX p2_custom ON \"S\".p2 (v);\nALTER INDEX \"S\".\"P_V\" ATTACH PARTITION \"S\".p2_custom;\n");

        var create = plan.Transactional.Operations.Single(static operation => operation.GenerateSql().Contains("CREATE INDEX \"p2_custom\"", StringComparison.Ordinal));
        StringAssert.Contains(create.GenerateSql(), "ALTER INDEX \"S\".\"P_V\" ATTACH PARTITION \"S\".\"p2_custom\";");
    }

    [TestMethod]
    public void AnIndexOfANewPartitionThatPostgreSqlMakesFromAChangedParentIsNotAttachedAgain()
    {
        var plan = Plan(
            Partitioned + "CREATE INDEX p_v ON public.p (v);\n",
            Partitioned + "CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (100) TO (200);\nCREATE INDEX p_v ON public.p (v DESC);\nCREATE INDEX p2_custom ON public.p2 (v DESC);\nALTER INDEX public.p_v ATTACH PARTITION public.p2_custom;\n",
            existing: [("public", "p_v")]);

        var transactional = TransactionalSql(plan);
        Assert.AreEqual(transactional.IndexOf("ATTACH PARTITION \"public\".\"p2_custom\"", StringComparison.Ordinal), transactional.LastIndexOf("ATTACH PARTITION \"public\".\"p2_custom\"", StringComparison.Ordinal), transactional);
    }

    [TestMethod]
    public void ADeclaredIndexIsAttachedToItsParentByItsName()
    {
        const string Parent = "CREATE INDEX \"P_V\" ON ONLY public.p (v);\n";
        var plan = Plan(Partitioned + Parent, Partitioned + Parent + "CREATE INDEX p1_v ON public.p1 (v);\nALTER INDEX public.\"P_V\" ATTACH PARTITION public.p1_v;\n");

        CollectionAssert.AreEqual(
            new[] { "CREATE INDEX CONCURRENTLY \"p1_v\" ON \"public\".\"p1\" USING btree (\"v\");", "ALTER INDEX \"public\".\"P_V\" ATTACH PARTITION \"public\".\"p1_v\";" },
            AfterCommitSql(plan));
        Assert.AreEqual("attach public.p1_v to public.P_V", plan.AfterCommit[1].Description);
    }

    [TestMethod]
    public void ThePartitionStepsOfAnIndexWrittenInCreateSchemaRunWithItsSchemaFirst()
    {
        const string Live = """
            CREATE SCHEMA s
                CREATE TABLE p (id integer NOT NULL, v integer) PARTITION BY RANGE (id)
                CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (100);

            """;
        var plan = Plan(Live, """
            CREATE SCHEMA s
                CREATE TABLE p (id integer NOT NULL, v integer) PARTITION BY RANGE (id)
                CREATE TABLE p1 PARTITION OF p FOR VALUES FROM (0) TO (100)
                CREATE TABLE p2 PARTITION OF p FOR VALUES FROM (100) TO (200)
                CREATE INDEX p_v ON p (v);
            """);

        var tail = plan.Transactional.Operations.OfType<PreservedStatementOperation>().Where(static operation => operation.Statement.Contains("p2_v_idx", StringComparison.Ordinal)).ToList();
        Assert.HasCount(2, tail, TransactionalSql(plan));
        Assert.IsTrue(tail.All(static operation => operation.SchemaElementOf == "s"));
        Assert.IsTrue(plan.AfterCommit.All(static step => step.SchemaElementOf == "s"));
    }

    // ── The script after the commit ────────────────────────────────────────────

    [TestMethod]
    public void ThePathIsPutBackBetweenAnElementsStepAndOneWrittenOnItsOwn()
    {
        var plan = new ConcurrentPublishPlan(
            new OperationBatch { Operations = [] },
            [new AfterCommitStep("SELECT 1;", "one") { SchemaElementOf = "s" }, new AfterCommitStep("SELECT 2;", "two")]);

        var script = plan.AfterCommitScript().Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.AreEqual(
            ConcurrentPublishPlan.Marker + "\n\n" + SchemaElementSession.EnterScript("s", null).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n\nSELECT 1;\n\nRESET search_path;\n\nSELECT 2;",
            script);
    }

    private static ConcurrentPublishPlan Plan(string liveSql, string projectSql, int serverMajorVersion = 18, IEnumerable<(string, string)>? existing = null)
    {
        var live = Build(liveSql);
        var project = Build(projectSql);
        return ConcurrentPublishPlan.Create(Generate(live, project), live, serverMajorVersion, new HashSet<(string, string)>(existing ?? []), project);
    }

    private static OperationBatch Generate(DatabaseModel live, DatabaseModel project)
        => new ScriptGenerator { FinishPartitionedIndexesAfterCommit = true }.Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));

    private static string[] AfterCommitSql(ConcurrentPublishPlan plan) => plan.AfterCommit.Select(static step => step.Sql).ToArray();

    private static string TransactionalSql(ConcurrentPublishPlan plan)
        => string.Join("\n", plan.Transactional.Operations.Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal)));

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

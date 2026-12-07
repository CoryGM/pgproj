using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-414: partition indexes and <c>ALTER INDEX ... ATTACH PARTITION</c> deployed as written. An <c>ON ONLY</c> parent is created after the partitions, each partition's index
/// after it, and attached; a child of a whole parent is created first and adopted. A live child is renamed or attached in place, never dropped on its own (PostgreSQL refuses
/// it): it goes with its parent or its partition. A partition this publish creates gets its index from PostgreSQL, renamed when the project names it otherwise.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PartitionIndexAttachDeployTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);

        """;

    private const string PgDumpForm = Partitioned + """
        CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
        CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
        CREATE INDEX p2_a_idx ON public.p2 USING btree (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
        """;

    private const string LiveWhole = Partitioned + """
        CREATE INDEX p_a_idx ON public.p USING btree (a);
        CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
        CREATE INDEX p2_a_idx ON public.p2 USING btree (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
        """;

    private const string LivePartial = Partitioned + """
        CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
        CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
        ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
        """;

    [TestMethod]
    public void ThePgDumpFormIsDeployedAsWritten()
    {
        var script = Script(DatabaseModel.Empty, Build(PgDumpForm));

        var parent = script.IndexOf("CREATE INDEX \"p_a_idx\" ON ONLY \"public\".\"p\" USING btree (\"a\");", StringComparison.Ordinal);
        var child = script.IndexOf("CREATE INDEX \"p1_a_idx\" ON \"public\".\"p1\" USING btree (\"a\");", StringComparison.Ordinal);
        var attach = script.IndexOf("ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p1_a_idx\";", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, parent, script);
        Assert.IsGreaterThan(script.IndexOf("CREATE TABLE \"public\".\"p2\"", StringComparison.Ordinal), parent, script);
        Assert.IsGreaterThan(parent, child, script);
        Assert.IsGreaterThan(child, attach, script);
        StringAssert.Contains(script, "ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p2_a_idx\";");
    }

    [TestMethod]
    public void APartialAttachIsDeployedAsWritten()
    {
        var script = Script(DatabaseModel.Empty, Build(LivePartial));

        StringAssert.Contains(script, "CREATE INDEX \"p_a_idx\" ON ONLY \"public\".\"p\"");
        StringAssert.Contains(script, "ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p1_a_idx\";");
        Assert.DoesNotContain("p2_a_idx", script);
    }

    [TestMethod]
    public void ACustomChildOfAWholeParentIsCreatedFirstAndAdopted()
    {
        var script = Script(DatabaseModel.Empty, Build(Partitioned + """
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
            """));

        Assert.IsLessThan(script.IndexOf("CREATE INDEX \"p_a_idx\"", StringComparison.Ordinal), script.IndexOf("CREATE INDEX \"p1_custom\"", StringComparison.Ordinal), script);
        Assert.DoesNotContain("ATTACH PARTITION \"public\".\"p1_custom\"", script);
    }

    [TestMethod]
    public void ASubPartitionChainIsDeployedLinkByLink()
    {
        var script = Script(DatabaseModel.Empty, Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.p11 PARTITION OF public.p1 FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON ONLY public.p1 (a);
            CREATE INDEX p11_a_idx ON public.p11 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p1_a_idx ATTACH PARTITION public.p11_a_idx;
            """));

        var top = script.IndexOf("CREATE INDEX \"p_a_idx\" ON ONLY", StringComparison.Ordinal);
        var middle = script.IndexOf("CREATE INDEX \"p1_a_idx\" ON ONLY", StringComparison.Ordinal);
        var leaf = script.IndexOf("CREATE INDEX \"p11_a_idx\" ON \"public\".\"p11\"", StringComparison.Ordinal);
        Assert.IsTrue(top >= 0 && middle > top && leaf > middle, script);
        Assert.IsGreaterThan(middle, script.IndexOf("ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p1_a_idx\";", StringComparison.Ordinal), script);
        Assert.IsGreaterThan(leaf, script.IndexOf("ALTER INDEX \"public\".\"p1_a_idx\" ATTACH PARTITION \"public\".\"p11_a_idx\";", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AnotherNameForALiveChildIsARenameInPlace()
    {
        var script = Script(Build(LiveWhole), Build(Partitioned + """
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
            """));

        Assert.AreEqual("ALTER INDEX \"public\".\"p1_a_idx\" RENAME TO \"p1_custom\";", script);
    }

    [TestMethod]
    public void AnUnattachedLiveIndexIsAttachedInPlace()
    {
        var live = Build(Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            CREATE INDEX p2_a_idx ON public.p2 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            """);

        var script = Script(live, Build(PgDumpForm));

        StringAssert.Contains(script, "ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p2_a_idx\";");
        Assert.DoesNotContain("DROP", script);
        Assert.DoesNotContain("CREATE", script);
    }

    [TestMethod]
    public void AChildAttachedToAnotherParentIsRefused()
    {
        const string TwoParents = Partitioned + "CREATE INDEX p_a_idx ON ONLY public.p (a);\nCREATE INDEX p_a2_idx ON ONLY public.p (a);\nCREATE INDEX p1_a_idx ON public.p1 (a);\n";

        var script = Script(Build(TwoParents + "ALTER INDEX public.p_a2_idx ATTACH PARTITION public.p1_a_idx;"), Build(TwoParents + "ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;"));

        StringAssert.Contains(script, "-- TODO:");
        StringAssert.Contains(script, "public.p1_a_idx");
        StringAssert.Contains(script, "public.p_a2_idx");
        StringAssert.Contains(script, "cannot detach");
        Assert.DoesNotContain("ATTACH PARTITION", script.Replace("-- TODO:", string.Empty, StringComparison.Ordinal).Split('\n').Where(static line => !line.StartsWith("--", StringComparison.Ordinal)).Aggregate(string.Empty, static (all, line) => all + line));
    }

    [TestMethod]
    public void ACustomChildTheProjectNoLongerNamesIsNotDropped()
    {
        // Defect 1: PostgreSQL refuses DROP INDEX of an attached partition index.
        var live = Build(Partitioned + """
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            CREATE INDEX p2_a_idx ON public.p2 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
            """);

        Assert.AreEqual(string.Empty, Script(live, Build(Partitioned + "CREATE INDEX p_a_idx ON public.p (a);")));
    }

    [TestMethod]
    public void ADroppedPartitionDoesNotDropItsAttachedIndexFirst()
    {
        // Defect 1: the partition's custom attached index went first as a DROP INDEX of its own, which PostgreSQL refuses.
        var live = Build(Partitioned + """
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            CREATE INDEX p2_custom ON public.p2 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_custom;
            """);

        var script = Script(live, Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON public.p (a);
            """));

        Assert.AreEqual("DROP TABLE \"public\".\"p2\";", script);
    }

    [TestMethod]
    public void ADroppedParentTakesItsChildrenWithIt()
    {
        var script = Script(Build(LiveWhole), Build(Partitioned));

        Assert.AreEqual("DROP INDEX \"public\".\"p_a_idx\";", script);
    }

    [TestMethod]
    public void ARebuiltParentCreatesTheProjectsChildrenAgainWithoutDroppingThem()
    {
        var live = Build(Partitioned + """
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            CREATE INDEX p2_a_idx ON public.p2 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
            """);

        var script = Script(live, Build(Partitioned + """
            CREATE INDEX p_a_idx ON public.p (a, b);
            CREATE INDEX p1_custom ON public.p1 (a, b);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
            """));

        Assert.AreEqual(1, CountOf(script, "DROP INDEX"), script);
        StringAssert.Contains(script, "DROP INDEX \"public\".\"p_a_idx\";");
        var child = script.IndexOf("CREATE INDEX \"p1_custom\" ON \"public\".\"p1\" USING btree (\"a\", \"b\");", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, child, script);
        Assert.IsGreaterThan(child, script.IndexOf("CREATE INDEX \"p_a_idx\" ON \"public\".\"p\"", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AddingTheMissingAttachValidatesTheParentInPlace()
    {
        var script = Script(Build(LivePartial), Build(PgDumpForm));

        Assert.DoesNotContain("DROP", script);
        Assert.DoesNotContain("CREATE INDEX \"p_a_idx\"", script);
        var create = script.IndexOf("CREATE INDEX \"p2_a_idx\" ON \"public\".\"p2\"", StringComparison.Ordinal);
        Assert.IsGreaterThanOrEqualTo(0, create, script);
        Assert.IsGreaterThan(create, script.IndexOf("ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p2_a_idx\";", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AParentLeftInvalidByADroppedPartitionIsValidatedByAttachingAgain()
    {
        // Q11: p2, the partition without an index, was dropped; PostgreSQL keeps the parent invalid. The live read marks it not valid; the probe on 14 to 18 showed an
        // ATTACH of an attached child validates it.
        var live = Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
            CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            """);
        live.Indexes = live.Indexes.ToDictionary(static pair => pair.Key, static pair => pair.Key == "public.p_a_idx" ? pair.Value with { IsValid = false } : pair.Value, SqlIdentifiers.NameComparer);

        var script = Script(live, Build("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON public.p (a);
            """));

        Assert.AreEqual("ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p1_a_idx\";", script);
    }

    [TestMethod]
    public void APartialLiveIndexAProjectWantsWholeWithoutChildrenIsRebuilt()
    {
        // G-412's rule where no partition index can be attached in place: p2 has none, and the project names none for it.
        var script = Script(Build(LivePartial), Build(Partitioned + "CREATE INDEX p_a_idx ON public.p (a);"));

        StringAssert.Contains(script, "DROP INDEX \"public\".\"p_a_idx\";");
        StringAssert.Contains(script, "CREATE INDEX \"p_a_idx\" ON \"public\".\"p\" USING btree (\"a\");");
    }

    [TestMethod]
    public void ANewPartitionsIndexIsTheCloneFoundThroughItsParent()
    {
        // Review finding 3: the clone is found in the catalog, by the parent it is attached to and its partition, not by a name guessed for it.
        var script = Script(Build(LiveWhole), Build(PgDumpForm + """

            CREATE TABLE public.p3 PARTITION OF public.p FOR VALUES IN (3);
            CREATE INDEX p3_a_idx ON public.p3 USING btree (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p3_a_idx;
            """));

        var table = script.IndexOf("CREATE TABLE \"public\".\"p3\"", StringComparison.Ordinal);
        var rename = script.IndexOf("inh.inhparent = '\"public\".\"p_a_idx\"'::regclass AND ind.indrelid = '\"public\".\"p3\"'::regclass", StringComparison.Ordinal);
        Assert.IsTrue(table >= 0 && rename > table, script);
        StringAssert.Contains(script, "'p3_a_idx'");
        Assert.DoesNotContain("CREATE INDEX", script);
    }

    [TestMethod]
    public void ANewPartitionsIndexWithAnotherNameIsRenamedFromItsParentsCloneOnly()
    {
        // Review finding 3: p_a_idx and p_a_hash both clone onto p3 as p3_a_idx and p3_a_idx1, in an order the script cannot know; the hash one is renamed.
        const string Parents = Partitioned + "CREATE INDEX p_a_idx ON public.p USING btree (a);\nCREATE INDEX p_a_hash ON public.p USING hash (a);\n";

        var script = Script(Build(Parents), Build(Parents + """
            CREATE TABLE public.p3 PARTITION OF public.p FOR VALUES IN (3);
            CREATE INDEX p3_hash ON public.p3 USING hash (a);
            ALTER INDEX public.p_a_hash ATTACH PARTITION public.p3_hash;
            """));

        StringAssert.Contains(script, "inh.inhparent = '\"public\".\"p_a_hash\"'::regclass AND ind.indrelid = '\"public\".\"p3\"'::regclass");
        StringAssert.Contains(script, "'p3_hash'");
        Assert.DoesNotContain("p3_a_idx", script);
        Assert.DoesNotContain("CREATE INDEX", script);
    }

    [TestMethod]
    public void UnderConcurrentlyAChangedWholeParentWithLiveClonesBuildsEveryPartitionsIndex()
    {
        // Review finding 1: the live clones counted as declared children, so the parent was made ON ONLY with no partition index, and never converged.
        var plan = Plan(LiveWhole, Partitioned + "CREATE INDEX p_a_idx ON public.p (a, b);");

        StringAssert.Contains(TransactionalSql(plan), "CREATE INDEX \"p_a_idx\" ON ONLY \"public\".\"p\" USING btree (\"a\", \"b\");");
        CollectionAssert.AreEqual(
            new[]
            {
                "CREATE INDEX CONCURRENTLY \"p1_a_b_idx\" ON \"public\".\"p1\" USING btree (\"a\", \"b\");",
                "ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p1_a_b_idx\";",
                "CREATE INDEX CONCURRENTLY \"p2_a_b_idx\" ON \"public\".\"p2\" USING btree (\"a\", \"b\");",
                "ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p2_a_b_idx\";",
            },
            plan.AfterCommit.Select(static step => step.Sql).ToArray());
    }

    [TestMethod]
    public void AnUnattachedLiveIndexANewWholeParentAdoptsIsNotAttachedFirst()
    {
        // Review finding 2: the in-place ATTACH ran before the parent's CREATE INDEX, which adopts the index anyway.
        var script = Script(Build(Partitioned + "CREATE INDEX p1_a_idx ON public.p1 USING btree (a);"), Build(Partitioned + """
            CREATE INDEX p_a_idx ON public.p USING btree (a);
            CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            """));

        Assert.AreEqual("CREATE INDEX \"p_a_idx\" ON \"public\".\"p\" USING btree (\"a\");", script);
    }

    [TestMethod]
    public void AnUnattachedLiveIndexIsAttachedAfterANewOnOnlyParent()
    {
        var script = Script(Build(Partitioned + "CREATE INDEX p1_a_idx ON public.p1 USING btree (a);"), Build(Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
            CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            """));

        var parent = script.IndexOf("CREATE INDEX \"p_a_idx\" ON ONLY", StringComparison.Ordinal);
        Assert.IsTrue(parent >= 0 && script.IndexOf("ATTACH PARTITION \"public\".\"p1_a_idx\"", StringComparison.Ordinal) > parent, script);
    }

    [TestMethod]
    public void AChildMovedToAnotherParentWhileItsOldParentIsDroppedIsCreatedAgainUnderIt()
    {
        // Review finding 4: refused, though the old parent's drop takes the child with it.
        var script = Script(Build(LivePartial), Build(Partitioned + """
            CREATE INDEX p_a_desc ON ONLY public.p USING btree (a DESC);
            CREATE INDEX p1_a_idx ON public.p1 USING btree (a DESC);
            ALTER INDEX public.p_a_desc ATTACH PARTITION public.p1_a_idx;
            """));

        Assert.DoesNotContain("-- TODO", script);
        Assert.AreEqual(1, CountOf(script, "DROP INDEX"), script);
        StringAssert.Contains(script, "DROP INDEX \"public\".\"p_a_idx\";");
        var parent = script.IndexOf("CREATE INDEX \"p_a_desc\" ON ONLY", StringComparison.Ordinal);
        var child = script.IndexOf("CREATE INDEX \"p1_a_idx\" ON \"public\".\"p1\" USING btree (\"a\" DESC);", StringComparison.Ordinal);
        var attach = script.IndexOf("ALTER INDEX \"public\".\"p_a_desc\" ATTACH PARTITION \"public\".\"p1_a_idx\";", StringComparison.Ordinal);
        Assert.IsTrue(parent >= 0 && child > parent && attach > child, script);
    }

    [TestMethod]
    public void ARenamedChildOfAParentLeftInvalidIsAttachedAgainUnderItsNewName()
    {
        // Review finding 5: the renamed child counted as newly attached, so nothing validated the parent.
        var script = Script(LeftInvalid("CREATE INDEX p1_a_idx ON public.p1 USING btree (a);\nALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;"), Build(OnePartition + """
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
            """));

        var rename = script.IndexOf("ALTER INDEX \"public\".\"p1_a_idx\" RENAME TO \"p1_custom\";", StringComparison.Ordinal);
        var attach = script.IndexOf("ALTER INDEX \"public\".\"p_a_idx\" ATTACH PARTITION \"public\".\"p1_custom\";", StringComparison.Ordinal);
        Assert.IsTrue(rename >= 0 && attach > rename, script);
        Assert.DoesNotContain("DROP", script);
    }

    [TestMethod]
    public void AParentLeftInvalidThatIsRebuiltIsNotAttachedAgain()
    {
        // The re-attach named p1_own, which the parent's drop takes with it (the project does not name it, Q1).
        var script = Script(LeftInvalid("CREATE INDEX p1_own ON public.p1 USING btree (a);\nALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_own;"), Build(OnePartition + "CREATE INDEX p_a_idx ON public.p (a, b);"));

        Assert.DoesNotContain("ATTACH PARTITION", script);
        StringAssert.Contains(script, "DROP INDEX \"public\".\"p_a_idx\";");
        StringAssert.Contains(script, "CREATE INDEX \"p_a_idx\" ON \"public\".\"p\" USING btree (\"a\", \"b\");");
    }

    private const string OnePartition = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);

        """;

    /// <summary>A live p_a_idx left invalid with p1's index attached (its uncovered partition dropped), as the live read gives it.</summary>
    private static DatabaseModel LeftInvalid(string children)
    {
        var live = Build(OnePartition + "CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);\n" + children);
        live.Indexes = live.Indexes.ToDictionary(static pair => pair.Key, static pair => pair.Key == "public.p_a_idx" ? pair.Value with { IsValid = false } : pair.Value, SqlIdentifiers.NameComparer);
        return live;
    }

    [TestMethod]
    public void UnderConcurrentlyADeclaredChildOfANewWholeParentIsBuiltOnceUnderItsOwnName()
    {
        // Defect 2: p1 got both the declared p1_custom and a clone p1_a_idx built by the parent's partition steps.
        var plan = Plan(Partitioned, Partitioned + """
            CREATE INDEX p_a ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_custom;
            """);

        StringAssert.Contains(TransactionalSql(plan), "CREATE INDEX \"p_a\" ON ONLY \"public\".\"p\" USING btree (\"a\");");
        Assert.DoesNotContain("p1_custom", TransactionalSql(plan));
        CollectionAssert.AreEqual(
            new[]
            {
                "CREATE INDEX CONCURRENTLY \"p1_custom\" ON \"public\".\"p1\" USING btree (\"a\");",
                "ALTER INDEX \"public\".\"p_a\" ATTACH PARTITION \"public\".\"p1_custom\";",
                "CREATE INDEX CONCURRENTLY \"p2_a_idx\" ON \"public\".\"p2\" USING btree (\"a\");",
                "ALTER INDEX \"public\".\"p_a\" ATTACH PARTITION \"public\".\"p2_a_idx\";",
            },
            plan.AfterCommit.Select(static step => step.Sql).ToArray());
    }

    [TestMethod]
    public void UnderConcurrentlyADeclaredChildOnAnExistingPartitionIsBuiltConcurrentlyThenAttached()
    {
        var plan = Plan(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);", Partitioned + """
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a_idx;
            """);

        Assert.DoesNotContain("p1_a_idx", TransactionalSql(plan));
        CollectionAssert.AreEqual(
            new[]
            {
                "CREATE INDEX CONCURRENTLY \"p1_a_idx\" ON \"public\".\"p1\" USING btree (\"a\");",
                "ALTER INDEX \"public\".\"p_a\" ATTACH PARTITION \"public\".\"p1_a_idx\";",
            },
            plan.AfterCommit.Select(static step => step.Sql).ToArray());
    }

    [TestMethod]
    public void UnderConcurrentlyADeclaredChildOnANewPartitionIsAttachedAtTheEndOfTheTransaction()
    {
        const string WithP3 = Partitioned + "CREATE TABLE public.p3 PARTITION OF public.p FOR VALUES IN (3);\n";
        var plan = Plan(Partitioned, WithP3 + """
            CREATE INDEX p_a ON public.p (a);
            CREATE INDEX p3_custom ON public.p3 (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p3_custom;
            """);

        var transactional = TransactionalSql(plan);
        var create = transactional.IndexOf("CREATE INDEX \"p3_custom\" ON \"public\".\"p3\"", StringComparison.Ordinal);
        var parent = transactional.IndexOf("CREATE INDEX \"p_a\" ON ONLY", StringComparison.Ordinal);
        var attach = transactional.IndexOf("ALTER INDEX \"public\".\"p_a\" ATTACH PARTITION \"public\".\"p3_custom\";", StringComparison.Ordinal);
        Assert.IsTrue(create >= 0 && parent >= 0 && attach > parent && attach > create, transactional);
        Assert.DoesNotContain("p3_a_idx", transactional + string.Join("\n", plan.AfterCommit.Select(static step => step.Sql)));
        Assert.HasCount(4, plan.AfterCommit);
    }

    [TestMethod]
    public void UnderConcurrentlyASubPartitionedTreeStaysInTheTransaction()
    {
        const string Tree = """
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.p11 PARTITION OF public.p1 FOR VALUES IN (1);

            """;
        var plan = Plan(Tree, Tree + """
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON ONLY public.p1 (a);
            CREATE INDEX p11_a_idx ON public.p11 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p1_a_idx ATTACH PARTITION public.p11_a_idx;
            """);

        Assert.IsEmpty(plan.AfterCommit);
        StringAssert.Contains(TransactionalSql(plan), "ALTER INDEX \"public\".\"p1_a_idx\" ATTACH PARTITION \"public\".\"p11_a_idx\";");
    }

    private static ConcurrentPublishPlan Plan(string liveSql, string projectSql)
    {
        var live = Build(liveSql);
        var project = Build(projectSql);
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));
        return ConcurrentPublishPlan.Create(batch, live, 18, new HashSet<(string, string)>());
    }

    private static string TransactionalSql(ConcurrentPublishPlan plan)
        => string.Join("\n", plan.Transactional.Operations.Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal)));

    private static int CountOf(string text, string part) => (text.Length - text.Replace(part, string.Empty, StringComparison.Ordinal).Length) / part.Length;

    private static string Script(DatabaseModel oldModel, DatabaseModel newModel)
    {
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
        // The notes a table's own operation writes (no column changes, keys deployed separately) are left out: the statements are what these tests are about.
        var lines = batch.Operations.Where(static operation => operation is not SchemaCreateOperation)
            .SelectMany(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
            .Where(static line => line.Length > 0 && (!line.StartsWith("-- ", StringComparison.Ordinal) || line.StartsWith("-- TODO:", StringComparison.Ordinal)));
        return string.Join("\n", lines).Trim();
    }

    private static DatabaseModel Build(string sql)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
        Assert.IsFalse(model.Diagnostics.Any(static d => d.Severity == SemanticDiagnosticSeverity.Error), string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
        return model;
    }
}

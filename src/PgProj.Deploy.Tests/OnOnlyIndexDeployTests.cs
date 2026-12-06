using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-412: an index the project writes <c>ON ONLY</c> its table is published so, as written (it was published without <c>ONLY</c>, which built it on every partition).
/// A changed one is dropped and created again <c>ON ONLY</c>; a live <c>ON ONLY</c> index the project states whole is rebuilt whole. Under <c>--concurrently</c> an index
/// <c>ON ONLY</c> a partitioned table, which PostgreSQL refuses to build concurrently and which builds nothing, stays in the transaction.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OnOnlyIndexDeployTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY RANGE (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES FROM (0) TO (10);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES FROM (10) TO (20);

        """;

    [TestMethod]
    public void AnOnOnlyIndexIsCreatedOnOnlyTheTable()
    {
        var script = Script(DatabaseModel.Empty, Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);"));

        StringAssert.Contains(script, "CREATE INDEX \"p_a\" ON ONLY \"public\".\"p\" USING btree (\"a\");");
    }

    [TestMethod]
    public void AnOnOnlyIndexIsCreatedAfterThePartitions()
    {
        // A partition created after it would get a clone of it.
        var script = Script(DatabaseModel.Empty, Build("CREATE INDEX p_a ON ONLY public.p (a);\n" + Partitioned));

        var index = script.IndexOf("CREATE INDEX \"p_a\"", StringComparison.Ordinal);
        Assert.IsTrue(index > script.IndexOf("CREATE TABLE \"public\".\"p1\"", StringComparison.Ordinal) && index > script.IndexOf("CREATE TABLE \"public\".\"p2\"", StringComparison.Ordinal), script);
    }

    [TestMethod]
    public void AnIndexWithoutOnlyIsCreatedWithoutIt()
    {
        var script = Script(DatabaseModel.Empty, Build(Partitioned + "CREATE INDEX p_a ON public.p (a);"));

        StringAssert.Contains(script, "CREATE INDEX \"p_a\" ON \"public\".\"p\" USING btree (\"a\");");
        Assert.DoesNotContain("ONLY", script);
    }

    [TestMethod]
    public void AChangedOnOnlyIndexIsDroppedAndCreatedAgainOnOnly()
    {
        var script = Script(Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);"), Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (b);"));

        StringAssert.Contains(script, "DROP INDEX");
        StringAssert.Contains(script, "CREATE INDEX \"p_a\" ON ONLY \"public\".\"p\" USING btree (\"b\");");
    }

    [TestMethod]
    public void ALiveOnOnlyIndexTheProjectStatesWholeIsRebuiltWhole()
    {
        var script = Script(Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);"), Build(Partitioned + "CREATE INDEX p_a ON public.p (a);"));

        StringAssert.Contains(script, "DROP INDEX");
        StringAssert.Contains(script, "CREATE INDEX \"p_a\" ON \"public\".\"p\" USING btree (\"a\");");
    }

    [TestMethod]
    public void AWholeLiveIndexIsLeftAloneForAProjectThatSaysOnOnly()
    {
        Assert.AreEqual(string.Empty, Script(Build(Partitioned + "CREATE INDEX p_a ON public.p (a);"), Build(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);")));
    }

    [TestMethod]
    public void UnderConcurrentlyAnOnOnlyIndexOnAPartitionedTableStaysInTheTransaction()
    {
        var plan = Plan(Partitioned, Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);");

        StringAssert.Contains(TransactionalSql(plan), "CREATE INDEX \"p_a\" ON ONLY \"public\".\"p\" USING btree (\"a\");");
        Assert.IsEmpty(plan.AfterCommit, string.Join("\n", plan.AfterCommit.Select(static step => step.Sql)));
        Assert.DoesNotContain("ATTACH PARTITION", TransactionalSql(plan));
    }

    [TestMethod]
    public void UnderConcurrentlyAChangedOnOnlyIndexStaysInTheTransaction()
    {
        var plan = Plan(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);", Partitioned + "CREATE INDEX p_a ON ONLY public.p (b);");

        var transactional = TransactionalSql(plan);
        StringAssert.Contains(transactional, "DROP INDEX");
        StringAssert.Contains(transactional, "CREATE INDEX \"p_a\" ON ONLY \"public\".\"p\" USING btree (\"b\");");
        Assert.IsEmpty(plan.AfterCommit);
    }

    [TestMethod]
    public void UnderConcurrentlyALiveOnOnlyIndexTheProjectStatesWholeIsBuiltOnEachPartition()
    {
        // G-271's path: the parent ON ONLY in the transaction, each partition's index built concurrently and attached.
        var plan = Plan(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);", Partitioned + "CREATE INDEX p_a ON public.p (a);");

        StringAssert.Contains(TransactionalSql(plan), "CREATE INDEX \"p_a\" ON ONLY \"public\".\"p\" USING btree (\"a\");");
        CollectionAssert.AreEqual(
            new[]
            {
                "CREATE INDEX CONCURRENTLY \"p1_a_idx\" ON \"public\".\"p1\" USING btree (\"a\");",
                "ALTER INDEX \"public\".\"p_a\" ATTACH PARTITION \"public\".\"p1_a_idx\";",
                "CREATE INDEX CONCURRENTLY \"p2_a_idx\" ON \"public\".\"p2\" USING btree (\"a\");",
                "ALTER INDEX \"public\".\"p_a\" ATTACH PARTITION \"public\".\"p2_a_idx\";",
            },
            plan.AfterCommit.Select(static step => step.Sql).ToArray());
    }

    [TestMethod]
    public void UnderConcurrentlyAnOnOnlyIndexOnAPlainTableIsBuiltConcurrentlyAsWritten()
    {
        // ONLY changes nothing on a table that is not partitioned, and PostgreSQL accepts it with CONCURRENTLY.
        const string Inherited = "CREATE TABLE public.t (a integer);\nCREATE TABLE public.c () INHERITS (public.t);\n";
        var plan = Plan(Inherited, Inherited + "CREATE INDEX t_a ON ONLY public.t (a);");

        Assert.AreEqual("CREATE INDEX CONCURRENTLY \"t_a\" ON ONLY \"public\".\"t\" USING btree (\"a\");", plan.AfterCommit[0].Sql);
    }

    [TestMethod]
    public void AnOnOnlyIndexThePartitionsIndexesAreAttachedToIsDeployedAsWritten()
    {
        // The shape pg_dump writes: since G-414 the partitions' indexes are their own objects, attached to the parent's, which stays ON ONLY; together they make it whole.
        var model = Build(Partitioned + """
            CREATE INDEX p_a ON ONLY public.p USING btree (a);
            CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
            CREATE INDEX p2_a_idx ON public.p2 USING btree (a);
            ALTER INDEX public.p_a ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p_a ATTACH PARTITION public.p2_a_idx;
            """);

        Assert.IsTrue(model.Indexes["public.p_a"].IsOnly);
        Assert.AreEqual("public.p_a", model.Indexes["public.p1_a_idx"].AttachedTo);
        Assert.AreEqual("public.p_a", model.Indexes["public.p2_a_idx"].AttachedTo);
        var script = Script(DatabaseModel.Empty, model);
        StringAssert.Contains(script, "CREATE INDEX \"p_a\" ON ONLY \"public\".\"p\" USING btree (\"a\");");
        StringAssert.Contains(script, "ALTER INDEX \"public\".\"p_a\" ATTACH PARTITION \"public\".\"p1_a_idx\";");
        StringAssert.Contains(script, "ALTER INDEX \"public\".\"p_a\" ATTACH PARTITION \"public\".\"p2_a_idx\";");
    }

    [TestMethod]
    public void AnAttachInAnotherFileAttachesTheIndex()
    {
        var model = new SemanticPipeline().Execute([
            new PgQueryParser().Parse(Partitioned + "CREATE INDEX p_a ON ONLY public.p (a);\nCREATE INDEX p1_own ON public.p1 (a);"),
            new PgQueryParser().Parse("ALTER INDEX public.p_a ATTACH PARTITION public.p1_own;"),
        ]);

        // G-414: the attach ties the partition's index to the parent's, whichever file it is in; the parent stays ON ONLY as written.
        Assert.IsTrue(model.Indexes["public.p_a"].IsOnly);
        Assert.AreEqual("public.p_a", model.Indexes["public.p1_own"].AttachedTo);
    }

    [TestMethod]
    public void AnAttachToAnotherIndexAttachesToThatOneOnly()
    {
        var model = Build(Partitioned + """
            CREATE INDEX p_a ON ONLY public.p (a);
            CREATE INDEX p_b ON ONLY public.p (b);
            CREATE INDEX p1_b_idx ON public.p1 (b);
            ALTER INDEX public.p_b ATTACH PARTITION public.p1_b_idx;
            """);

        Assert.IsTrue(model.Indexes["public.p_a"].IsOnly);
        Assert.IsTrue(model.Indexes["public.p_b"].IsOnly);
        Assert.AreEqual("public.p_b", model.Indexes["public.p1_b_idx"].AttachedTo);
        Assert.IsFalse(model.Indexes.Values.Any(static index => index.AttachedTo == "public.p_a"));
    }

    private static string Script(DatabaseModel oldModel, DatabaseModel newModel)
    {
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
        return string.Join("\n", batch.Operations.Where(static operation => operation is not SchemaCreateOperation).Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal))).Trim();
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

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

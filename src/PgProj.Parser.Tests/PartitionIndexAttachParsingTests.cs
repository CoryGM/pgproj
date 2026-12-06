namespace PgProj.Parser.Tests;

/// <summary>
/// G-414: <c>ALTER INDEX parent ATTACH PARTITION child</c> ties a partition's index to the parent's as written. The applier sets the child's
/// <see cref="IndexNode.AttachedTo"/> and keeps both indexes as the project wrote them: the parent keeps its <c>ON ONLY</c>, and the child is no longer folded into it.
/// </summary>
[TestClass]
public sealed class PartitionIndexAttachParsingTests
{
    private const string Partitioned = """
        CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
        CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
        CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);

        """;

    [TestMethod]
    public void ThePgDumpFormKeepsTheOnOnlyParentAndEachAttachedChild()
    {
        var (nodes, diagnostics) = Apply(Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p USING btree (a);
            CREATE INDEX p1_a_idx ON public.p1 USING btree (a);
            CREATE INDEX p2_a_idx ON public.p2 USING btree (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p2_a_idx;
            """);

        Assert.IsEmpty(diagnostics, string.Join("; ", diagnostics.Select(static d => d.Message)));
        var indexes = nodes.OfType<IndexNode>().ToDictionary(static index => index.Name!);
        Assert.IsTrue(indexes["p_a_idx"].IsOnly, "the parent stays ON ONLY, as written");
        Assert.IsNull(indexes["p_a_idx"].AttachedTo);
        Assert.AreEqual("public.p_a_idx", indexes["p1_a_idx"].AttachedTo);
        Assert.AreEqual("public.p_a_idx", indexes["p2_a_idx"].AttachedTo);
        Assert.IsFalse(nodes.OfType<AlterIndexAttachPartitionNode>().Any(), "the marker is folded away");
    }

    [TestMethod]
    public void APartialAttachLeavesTheParentOnOnly()
    {
        var (nodes, _) = Apply(Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            """);

        var indexes = nodes.OfType<IndexNode>().ToDictionary(static index => index.Name!);
        Assert.IsTrue(indexes["p_a_idx"].IsOnly);
        Assert.AreEqual("public.p_a_idx", indexes["p1_a_idx"].AttachedTo);
    }

    [TestMethod]
    public void ACustomNamedChildOfAWholeParentIsAttached()
    {
        var (nodes, _) = Apply(Partitioned + """
            CREATE INDEX p_a_idx ON public.p (a);
            CREATE INDEX p1_custom ON public.p1 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_custom;
            """);

        var indexes = nodes.OfType<IndexNode>().ToDictionary(static index => index.Name!);
        Assert.IsFalse(indexes["p_a_idx"].IsOnly);
        Assert.AreEqual("public.p_a_idx", indexes["p1_custom"].AttachedTo);
    }

    [TestMethod]
    public void TheAttachMayBeInAnotherFileAndBeforeTheIndexes()
    {
        var parser = new PgQueryParser();
        var trees = AlterTableColumnApplier.Apply([
            parser.Parse("ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;"),
            parser.Parse(Partitioned + "CREATE INDEX p_a_idx ON ONLY public.p (a);\nCREATE INDEX p1_a_idx ON public.p1 (a);"),
        ]);

        Assert.AreEqual("public.p_a_idx", trees[1].Nodes.OfType<IndexNode>().Single(static index => index.Name == "p1_a_idx").AttachedTo);
        Assert.IsFalse(trees.SelectMany(static tree => tree.Diagnostics).Any(), string.Join("; ", trees.SelectMany(static tree => tree.Diagnostics).Select(static d => d.Message)));
    }

    [TestMethod]
    public void ASubPartitionIsAChainOfLinks()
    {
        var (nodes, diagnostics) = Apply("""
            CREATE TABLE public.p (a integer, b integer) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1) PARTITION BY LIST (b);
            CREATE TABLE public.p11 PARTITION OF public.p1 FOR VALUES IN (1);
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON ONLY public.p1 (a);
            CREATE INDEX p11_a_idx ON public.p11 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p1_a_idx ATTACH PARTITION public.p11_a_idx;
            """);

        Assert.IsEmpty(diagnostics);
        var indexes = nodes.OfType<IndexNode>().ToDictionary(static index => index.Name!);
        Assert.AreEqual("public.p_a_idx", indexes["p1_a_idx"].AttachedTo);
        Assert.AreEqual("public.p1_a_idx", indexes["p11_a_idx"].AttachedTo);
        Assert.IsTrue(indexes["p1_a_idx"].IsOnly);
    }

    [TestMethod]
    public void AnUnqualifiedAttachIsInTheDefaultSchema()
    {
        var (nodes, _) = Apply(Partitioned + """
            CREATE INDEX p_a_idx ON ONLY p (a);
            CREATE INDEX p1_a_idx ON p1 (a);
            ALTER INDEX p_a_idx ATTACH PARTITION p1_a_idx;
            """);

        Assert.AreEqual("public.p_a_idx", nodes.OfType<IndexNode>().Single(static index => index.Name == "p1_a_idx").AttachedTo);
    }

    [TestMethod]
    public void AnAttachNamingNoIndexIsAnError()
    {
        var (_, diagnostics) = Apply(Partitioned + "CREATE INDEX p_a_idx ON ONLY public.p (a);\nALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_missing;");

        var error = diagnostics.Single(static d => d.Severity == SqlDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_missing");
        StringAssert.Contains(error.Message, "declares no index public.p1_missing");
    }

    [TestMethod]
    public void AChildAttachedToTwoParentsIsAnError()
    {
        var (_, diagnostics) = Apply(Partitioned + """
            CREATE INDEX p_a_idx ON ONLY public.p (a);
            CREATE INDEX p_a2_idx ON ONLY public.p (a);
            CREATE INDEX p1_a_idx ON public.p1 (a);
            ALTER INDEX public.p_a_idx ATTACH PARTITION public.p1_a_idx;
            ALTER INDEX public.p_a2_idx ATTACH PARTITION public.p1_a_idx;
            """);

        StringAssert.Contains(diagnostics.Single(static d => d.Severity == SqlDiagnosticSeverity.Error).Message, "attached to public.p_a_idx already");
    }

    [TestMethod]
    public void APartitionKeyConstraintKeepsItsG237Handling()
    {
        // A key constraint child is not modeled by AttachedTo (a known limit): one with the generated name is still dropped, one with its own name kept.
        var (nodes, diagnostics) = Apply("""
            CREATE TABLE public.p (a integer NOT NULL) PARTITION BY LIST (a);
            CREATE TABLE public.p1 PARTITION OF public.p FOR VALUES IN (1);
            CREATE TABLE public.p2 PARTITION OF public.p FOR VALUES IN (2);
            ALTER TABLE ONLY public.p ADD CONSTRAINT p_pkey PRIMARY KEY (a);
            ALTER TABLE ONLY public.p1 ADD CONSTRAINT p1_pkey PRIMARY KEY (a);
            ALTER TABLE ONLY public.p2 ADD CONSTRAINT p2_own PRIMARY KEY (a);
            ALTER INDEX public.p_pkey ATTACH PARTITION public.p1_pkey;
            ALTER INDEX public.p_pkey ATTACH PARTITION public.p2_own;
            """);

        Assert.IsEmpty(diagnostics);
        CollectionAssert.AreEquivalent(new[] { "p_pkey", "p2_own" }, nodes.OfType<ConstraintNode>().Select(static constraint => constraint.Name).ToArray());
    }

    private static (IReadOnlyList<SqlNode> Nodes, IReadOnlyList<SqlDiagnostic> Diagnostics) Apply(string sql)
    {
        var tree = AlterTableColumnApplier.Apply([new PgQueryParser().Parse(sql)]).Single();
        return (tree.Nodes, tree.Diagnostics.Where(static d => d.Source == AlterTableColumnApplier.DiagnosticSource).ToArray());
    }
}

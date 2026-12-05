using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Core.Tests;

/// <summary>
/// G-412: <c>pg_get_indexdef</c> writes <c>ON ONLY</c> for every index on a partitioned table, whole or not. The live read keeps it only for one PostgreSQL shows was made
/// <c>ON ONLY</c> (invalid, with some partition's index not attached), and takes it out of a whole one, so the model, the snapshot and <c>init</c>'s scaffold say
/// <c>ON ONLY</c> exactly then.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class OnOnlyIndexLiveLoaderTests
{
    [TestMethod]
    [DataRow("CREATE INDEX p_a ON ONLY p USING btree (a)", "p_a", false, "CREATE INDEX p_a ON p USING btree (a)")]
    [DataRow("CREATE INDEX p_a ON ONLY p USING btree (a)", "p_a", true, "CREATE INDEX p_a ON ONLY p USING btree (a)")]
    [DataRow("CREATE UNIQUE INDEX p_a ON ONLY s.p USING btree (a) WHERE (a > 0)", "p_a", false, "CREATE UNIQUE INDEX p_a ON s.p USING btree (a) WHERE (a > 0)")]
    [DataRow("CREATE INDEX \"P a\" ON ONLY \"ONLY\" USING btree (a)", "\"P a\"", false, "CREATE INDEX \"P a\" ON \"ONLY\" USING btree (a)")]
    [DataRow("CREATE INDEX t_a ON t USING btree (a)", "t_a", false, "CREATE INDEX t_a ON t USING btree (a)")]
    [DataRow("CREATE INDEX t_a ON t USING btree (a)", "t_a", true, "CREATE INDEX t_a ON ONLY t USING btree (a)")]
    // A table whose name starts like the keyword is not taken for it.
    [DataRow("CREATE INDEX t_a ON only_t USING btree (a)", "t_a", false, "CREATE INDEX t_a ON only_t USING btree (a)")]
    public void OnOnlyIsWrittenOnlyWhenTheIndexShowsIt(string definition, string quotedName, bool isOnly, string expected)
    {
        Assert.AreEqual(expected, LiveDatabaseModelLoader.WithOnlyAsShown(definition, quotedName, isOnly));
    }

    [TestMethod]
    public void TheReadDefinitionParsesWithItsOnly()
    {
        var parser = new PgQueryParser();

        Assert.IsTrue(parser.Parse(LiveDatabaseModelLoader.WithOnlyAsShown("CREATE INDEX p_a ON ONLY public.p USING btree (a)", "p_a", isOnly: true)).Indexes.Single().IsOnly);
        Assert.IsFalse(parser.Parse(LiveDatabaseModelLoader.WithOnlyAsShown("CREATE INDEX p_a ON ONLY public.p USING btree (a)", "p_a", isOnly: false)).Indexes.Single().IsOnly);
    }

    [TestMethod]
    public void TheSnapshotKeepsTheOnlyOfAnIndexThatShowsIt()
    {
        var snapshotSql = LiveDatabaseModelLoader.GenerateSnapshotSql(
            [new LiveSchemaSnapshot("public")],
            [],
            [],
            [new LiveIndexSnapshot("public", "p", "p_a", LiveDatabaseModelLoader.WithOnlyAsShown("CREATE INDEX p_a ON ONLY public.p USING btree (a)", "p_a", isOnly: true))]);

        StringAssert.Contains(snapshotSql, "CREATE INDEX p_a ON ONLY public.p USING btree (a);");
    }
}

using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-421: each setting of a collation is a change on its own, found by mutation testing: the provider, <c>LC_COLLATE</c>, and <c>LC_CTYPE</c>; a copy of a built-in
/// collation the server has not resolved is compared by the name it copies, on either side, and by its comment.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class CollationSettingDiffTests
{
    [TestMethod]
    public void TheProviderIsReported()
    {
        // A libc locale sets LC_COLLATE and LC_CTYPE too, so the provider is not the only difference; it is reported as one of them.
        var details = new DiffEngine().Diff(
            Build("CREATE COLLATION public.c1 (provider = libc, locale = 'und');"),
            Build("CREATE COLLATION public.c1 (provider = icu, locale = 'und');")).Modified.Single().Details;

        var detail = details.Single(static detail => detail.PropertyName == nameof(CollationDefinition.Provider));
        Assert.AreEqual("libc", detail.OldValue?.ToString());
        Assert.AreEqual("icu", detail.NewValue?.ToString());
    }

    [TestMethod]
    public void LcCollateAloneIsAChange()
    {
        var detail = SingleDetail(
            Build("CREATE COLLATION public.c1 (lc_collate = 'C', lc_ctype = 'C');"),
            Build("CREATE COLLATION public.c1 (lc_collate = 'POSIX', lc_ctype = 'C');"));

        Assert.AreEqual(nameof(CollationDefinition.LcCollate), detail.PropertyName);
        Assert.AreEqual("C", detail.OldValue?.ToString());
        Assert.AreEqual("POSIX", detail.NewValue?.ToString());
    }

    [TestMethod]
    public void LcCtypeAloneIsAChange()
    {
        var detail = SingleDetail(
            Build("CREATE COLLATION public.c1 (lc_collate = 'C', lc_ctype = 'C');"),
            Build("CREATE COLLATION public.c1 (lc_collate = 'C', lc_ctype = 'POSIX');"));

        Assert.AreEqual(nameof(CollationDefinition.LcCtype), detail.PropertyName);
    }

    [TestMethod]
    [DataRow(true, DisplayName = "the live side is the copy")]
    [DataRow(false, DisplayName = "the project is the copy")]
    public void AnUnresolvedCopyAgainstSettingsDiffersOnlyByWhatItCopies(bool liveIsCopy)
    {
        var copy = Build("CREATE COLLATION public.c1 FROM \"C\";");
        var settings = Build("CREATE COLLATION public.c1 (locale = 'C');");

        var detail = liveIsCopy ? SingleDetail(copy, settings) : SingleDetail(settings, copy);

        Assert.AreEqual(nameof(CollationDefinition.FromName), detail.PropertyName);
    }

    [TestMethod]
    public void TheCommentOfAnUnresolvedCopyIsCompared()
    {
        var detail = SingleDetail(
            Build("CREATE COLLATION public.c1 FROM \"C\"; COMMENT ON COLLATION public.c1 IS 'old';"),
            Build("CREATE COLLATION public.c1 FROM \"C\"; COMMENT ON COLLATION public.c1 IS 'new';"));

        Assert.AreEqual(nameof(CollationDefinition.Comment), detail.PropertyName);
        Assert.AreEqual("old", detail.OldValue?.ToString());
        Assert.AreEqual("new", detail.NewValue?.ToString());
    }

    private static ModificationDetail SingleDetail(DatabaseModel live, DatabaseModel project)
    {
        var changes = new DiffEngine().Diff(live, project);
        Assert.IsEmpty(changes.Added);
        Assert.IsEmpty(changes.Removed);
        var details = changes.Modified.Single().Details;
        Assert.HasCount(1, details, string.Join(", ", details.Select(static detail => $"{detail.PropertyName}: {detail.OldValue} -> {detail.NewValue}")));
        return details[0];
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

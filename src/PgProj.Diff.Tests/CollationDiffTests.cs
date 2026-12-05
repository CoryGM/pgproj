using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>G-148: a collation is compared by provider, locale, libc locales, determinism, and rules; the same collation written another way is no change.</summary>
[TestClass]
[DoNotParallelize]
public sealed class CollationDiffTests
{
    private static string Icu(string options) => "CREATE COLLATION app.ci (provider = icu, " + options + ");";

    [TestMethod]
    public void ACollationDiffedWithItselfIsEmpty()
    {
        var model = Build(Icu("locale = 'und-u-ks-level2', deterministic = false"));

        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(model, model)));
    }

    [TestMethod]
    [DataRow("locale = 'en_US'", "locale = 'en-us'")]
    [DataRow("locale = 'und', deterministic = true", "locale = 'und'")]
    [DataRow("lc_collate = 'und'", "locale = 'und'")]
    public void TheSameCollationWrittenTwoWaysReportsNothing(string first, string second)
    {
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(Build(Icu(first)), Build(Icu(second)))));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(Build(Icu(second)), Build(Icu(first)))));
    }

    [TestMethod]
    [DataRow("locale = 'und'", "locale = 'de'", "Locale")]
    [DataRow("locale = 'und'", "locale = 'und', deterministic = false", "IsDeterministic")]
    [DataRow("locale = 'und'", "locale = 'und', rules = '&a<b'", "Rules")]
    public void ARealChangeIsReportedWithTheProperty(string first, string second, string property)
    {
        var changes = new DiffEngine().Diff(Build(Icu(first)), Build(Icu(second)));

        var modified = changes.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Collation);
        Assert.IsTrue(modified.Details.Any(detail => detail.PropertyName == property), string.Join(", ", modified.Details.Select(static d => d.PropertyName)));
    }

    [TestMethod]
    public void TheProviderIsCompared()
    {
        var changes = new DiffEngine().Diff(Build("CREATE COLLATION app.ci (locale = 'C');"), Build(Icu("locale = 'und'")));

        Assert.AreEqual(1, changes.Modified.Count(static change => change.NodeKind == ChangeNodeKind.Collation));
    }

    [TestMethod]
    public void AnAddedAndARemovedCollationAreReported()
    {
        var empty = Build("CREATE SCHEMA app;");
        var with = Build(Icu("locale = 'und'"));

        Assert.AreEqual(1, new DiffEngine().Diff(empty, with).Added.Count(static change => change.NodeKind == ChangeNodeKind.Collation));
        Assert.AreEqual(1, new DiffEngine().Diff(with, empty).Removed.Count(static change => change.NodeKind == ChangeNodeKind.Collation));
    }

    // G-397: PostgreSQL stores a copy's settings, never the FROM, so a copy is compared by them.
    [TestMethod]
    public void ACopyOfAProjectCollationEqualsTheSameSettingsWrittenOut()
    {
        var copy = Build(Icu("locale = 'und-u-ks-level2', deterministic = false").Replace("app.ci", "app.src", StringComparison.Ordinal) + " CREATE COLLATION app.ci FROM app.src;");
        var written = Build(Icu("locale = 'und-u-ks-level2', deterministic = false").Replace("app.ci", "app.src", StringComparison.Ordinal) + Icu("locale = 'und-u-ks-level2', deterministic = false"));

        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(written, copy)));
        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(copy, written)));
    }

    [TestMethod]
    public void ACopyWhoseSourceChangedIsReportedAsChanged()
    {
        var before = Build("CREATE COLLATION app.src (provider = icu, locale = 'de'); CREATE COLLATION app.ci FROM app.src;");
        var after = Build("CREATE COLLATION app.src (provider = icu, locale = 'fr'); CREATE COLLATION app.ci FROM app.src;");

        var modified = new DiffEngine().Diff(before, after).Modified.Where(static change => change.NodeKind == ChangeNodeKind.Collation).ToArray();

        Assert.AreEqual(2, modified.Length);
        Assert.IsTrue(modified.All(static change => change.Details.Any(static detail => detail.PropertyName == "Locale")));
    }

    [TestMethod]
    public void ACopyOfABuiltInCollationIsComparedByTheNameItCopiesBetweenTwoProjects()
    {
        var same = new DiffEngine().Diff(Build("CREATE COLLATION app.ci FROM \"C\";"), Build("CREATE COLLATION app.ci FROM pg_catalog.\"C\";"));
        var other = new DiffEngine().Diff(Build("CREATE COLLATION app.ci FROM \"C\";"), Build("CREATE COLLATION app.ci FROM \"POSIX\";"));

        Assert.IsTrue(IsEmpty(same));
        Assert.IsTrue(other.Modified.Single(static change => change.NodeKind == ChangeNodeKind.Collation).Details.Any(static detail => detail.PropertyName == "FromName"));
    }

    [TestMethod]
    public void AnUnresolvedCopyDiffersFromACollationWithSettings()
    {
        // As against a database before the server resolves the source: not shown to be the same.
        var changes = new DiffEngine().Diff(Build("CREATE COLLATION app.ci (locale = 'C');"), Build("CREATE COLLATION app.ci FROM \"C\";"));

        Assert.AreEqual(1, changes.Modified.Count(static change => change.NodeKind == ChangeNodeKind.Collation));
    }

    [TestMethod]
    public void ACopyResolvedByTheServerEqualsTheLiveSettings()
    {
        var live = Build("CREATE COLLATION app.ci (locale = 'C');");
        var project = Build("CREATE COLLATION app.ci FROM \"C\";");
        project.Collations = project.Collations.ToDictionary(static pair => pair.Key, static pair => pair.Value with { Provider = "libc", LcCollate = "C", LcCtype = "C", IsFromResolved = true });

        Assert.IsTrue(IsEmpty(new DiffEngine().Diff(live, project)));
    }

    private static bool IsEmpty(ChangeSet diff) => diff.Added.Count + diff.Removed.Count + diff.Modified.Count == 0;

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

namespace PgProj.Core.Tests;

/// <summary>
/// G-413: a source read takes a fingerprint of the catalogs it describes before and after, to notice a change committed in between. The comparison, the SQL it
/// takes, and the message are tested here; the read against a real server is in <c>SourceSnapshotReadEndToEndTests</c>.
/// </summary>
[TestClass]
public sealed class LiveReadFingerprintTests
{
    [TestMethod]
    public void TheSameFingerprintIsNoChange()
    {
        // Arrange
        string[] before = ["pg_class:10:500", "pg_proc:3:70"];

        // Act
        var changed = LiveReadFingerprint.Differences(before, [.. before]);

        // Assert
        Assert.IsEmpty(changed);
    }

    [TestMethod]
    public void ACatalogWithAnotherCountOrSumIsNamed()
    {
        // Act
        var changed = LiveReadFingerprint.Differences(
            ["pg_attribute:50:900", "pg_class:10:500", "pg_proc:3:70"],
            ["pg_attribute:50:901", "pg_class:11:500", "pg_proc:3:70"]);

        // Assert
        CollectionAssert.AreEqual(new[] { "pg_attribute", "pg_class" }, changed.ToArray());
    }

    [TestMethod]
    public void ACatalogOnlyOneSideHasIsAChange()
    {
        // Act
        var changed = LiveReadFingerprint.Differences(["pg_class:10:500"], ["pg_class:10:500", "pg_trigger:0:0"]);

        // Assert
        CollectionAssert.AreEqual(new[] { "pg_trigger" }, changed.ToArray());
    }

    [TestMethod]
    public void PublicationNamespacesAreReadFromPostgreSql15()
    {
        // Act and assert
        Assert.DoesNotContain("pg_publication_namespace", LiveReadFingerprint.Sql(14));
        Assert.Contains("pg_publication_namespace", LiveReadFingerprint.Sql(15));
        Assert.Contains("pg_publication_namespace", LiveReadFingerprint.Sql(18));
    }

    [TestMethod]
    public void AnotherSessionsTemporaryObjectsAreLeftOut()
    {
        // Act
        var sql = LiveReadFingerprint.Sql(18);

        // Assert
        Assert.Contains("relpersistence <> 't'", sql);
        Assert.Contains("attrelid not in (select oid from tmprel)", sql);
        Assert.Contains("^pg_(toast_)?temp_", sql);
    }

    [TestMethod]
    public void TheMessageSaysToRunItAgain()
    {
        // Act
        var exception = new SourceChangedException(["pg_class"], null);

        // Assert
        Assert.AreEqual("the source database changed while it was read, so what was read could mix two states of it. Run it again.", exception.Message);
        CollectionAssert.AreEqual(new[] { "pg_class" }, exception.ChangedCatalogs.ToArray());
    }
}

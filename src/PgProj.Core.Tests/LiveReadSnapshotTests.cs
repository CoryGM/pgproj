namespace PgProj.Core.Tests;

/// <summary>
/// G-404: a source database is read in a snapshot one connection exports and short transactions on another import. <c>SET TRANSACTION SNAPSHOT</c> takes no
/// parameter, so the identifier is written as a literal. The read against a real server is in <c>SourceSnapshotReadEndToEndTests</c>.
/// </summary>
[TestClass]
public sealed class LiveReadSnapshotTests
{
    [TestMethod]
    public void TheSnapshotIdentifierIsQuotedAsALiteral()
    {
        // Act
        var plain = LiveReadSnapshot.QuoteLiteral("00000003-0000001B-1");
        var quoted = LiveReadSnapshot.QuoteLiteral("a'b");

        // Assert
        Assert.AreEqual("'00000003-0000001B-1'", plain);
        Assert.AreEqual("'a''b'", quoted);
    }

    [TestMethod]
    public async Task ExportingNeedsAConnection()
    {
        // Act and assert
        await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => LiveReadSnapshot.ExportAsync(null!, CancellationToken.None));
    }
}

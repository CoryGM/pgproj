using Npgsql;

namespace Hkmast.Engine.Tests;

/// <summary>
/// G-455: nothing set a command timeout, so Npgsql's default of 30 seconds stopped any longer statement of <c>publish --execute</c>. A connection now has no limit
/// unless its connection string gives one.
/// </summary>
[TestClass]
public sealed class CommandTimeoutTests
{
    private const string Connection = "Host=localhost;Port=5432;Database=shop;Username=app;Password=secret";

    [TestMethod]
    public void AConnectionStringWithoutOneHasNoLimit()
    {
        var adjusted = new NpgsqlConnectionStringBuilder(LiveComparison.WithoutCommandTimeout(Connection));

        Assert.AreEqual(0, adjusted.CommandTimeout);
        Assert.IsTrue(adjusted.TcpKeepAlive, "a silent network is found dead, as libpq finds it");
        Assert.AreEqual("localhost", adjusted.Host);
        Assert.AreEqual("shop", adjusted.Database);
        Assert.AreEqual("secret", adjusted.Password);
    }

    [TestMethod]
    [DataRow("Command Timeout=45")]
    [DataRow("CommandTimeout=45")]
    [DataRow("command timeout = 45")]
    public void OneTheConnectionStringGivesIsKept(string setting)
    {
        var connection = $"{Connection};{setting}";

        Assert.AreEqual(connection, LiveComparison.WithoutCommandTimeout(connection));
        Assert.AreEqual(45, new NpgsqlConnectionStringBuilder(LiveComparison.WithoutCommandTimeout(connection)).CommandTimeout);
    }

    [TestMethod]
    public void TcpKeepalivesTheConnectionStringTurnsOffStayOff()
        => Assert.IsFalse(new NpgsqlConnectionStringBuilder(LiveComparison.WithoutCommandTimeout(Connection + ";Tcp Keepalive=false")).TcpKeepAlive);

    [TestMethod]
    public void AGivenZeroIsKept()
        => Assert.AreEqual(0, new NpgsqlConnectionStringBuilder(LiveComparison.WithoutCommandTimeout(Connection + ";Command Timeout=0")).CommandTimeout);
}

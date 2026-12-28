// G-459 (package P5)
namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-415, G-416: the statements around an object written inside <c>CREATE SCHEMA s</c>. A session path with no entries is put back with <c>RESET search_path</c>, as
/// one that is not set is: <c>SET search_path TO ;</c> is not SQL.
/// </summary>
[TestClass]
public sealed class SchemaElementSessionDeployTests
{
    [TestMethod]
    public void AnEmptySessionPathIsPutBackWithReset()
        => Assert.AreEqual("RESET search_path;", SchemaElementSession.LeaveStatement([]));

    [TestMethod]
    public void ASchemaIsRequired()
        => Assert.ThrowsExactly<ArgumentNullException>(static () => SchemaElementSession.EnterStatement(null!, null));
}

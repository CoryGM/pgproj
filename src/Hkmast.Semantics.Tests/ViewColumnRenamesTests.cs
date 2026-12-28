// G-460 (package P3)
namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-460 (package P3): how <see cref="ViewColumnRenames"/> reads a live view's output column (<c>name type</c>, the name as <c>quote_ident</c> writes it, G-276)
/// and takes a name's quotes off, at the edges: a quoted name with no type or no closing quote, a doubled quote inside one, and a name with no type.
/// </summary>
[TestClass]
public sealed class ViewColumnRenamesTests
{
    [TestMethod]
    public void PlanRefusesANullList()
    {
        Assert.AreEqual("oldColumns", Assert.ThrowsExactly<ArgumentNullException>(() => ViewColumnRenames.Plan(null!, ["a integer"])).ParamName);
        Assert.AreEqual("newColumns", Assert.ThrowsExactly<ArgumentNullException>(() => ViewColumnRenames.Plan([], null!)).ParamName);
    }

    [TestMethod]
    [DataRow("\"Total\" numeric", "\"Total\"", "numeric")]
    [DataRow("\"a\"\"b\" text", "\"a\"\"b\"", "text")]
    [DataRow("\"a b\"", "\"a b\"", "")]
    [DataRow("\"unclosed", "\"unclosed", "")]
    [DataRow("plain", "plain", "")]
    [DataRow("plain integer", "plain", "integer")]
    [DataRow(" integer", "", "integer")]
    public void SplitReadsTheNameAndTheType(string column, string name, string type)
        => Assert.AreEqual((name, type), ViewColumnRenames.Split(column));

    [TestMethod]
    [DataRow("\"Total\"", "Total")]
    [DataRow("\"a\"\"b\"", "a\"b")]
    [DataRow("\"\"", "")]
    [DataRow("\"", "\"")]
    [DataRow("\"open", "\"open")]
    [DataRow("close\"", "close\"")]
    [DataRow("plain", "plain")]
    public void UnquoteTakesOffOnlyAPairOfQuotes(string name, string expected)
        => Assert.AreEqual(expected, ViewColumnRenames.Unquote(name));
}

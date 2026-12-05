using PgProj.Parser;

namespace PgProj.Parser.Tests;

/// <summary>
/// G-376: a key joins names with dots. A name with a dot or a double quote in it, or a space at either end, is quoted in a key, so <c>"a.b".c</c> and
/// <c>a."b.c"</c>, or <c>" t"</c> and <c>t</c>, have two keys; every other name is written as it was, so its key does not change.
/// </summary>
[TestClass]
public sealed class KeyPartTests
{
    [TestMethod]
    [DataRow("t", "t")]
    [DataRow("Orders", "Orders")]
    [DataRow("my col", "my col")]
    [DataRow("order", "order")]
    [DataRow("t$1", "t$1")]
    [DataRow("a.b", "\"a.b\"")]
    [DataRow(" t", "\" t\"")]
    [DataRow("t ", "\"t \"")]
    [DataRow("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [DataRow("\tt", "\"\tt\"")]
    public void ANameIsQuotedInAKeyOnlyWhenItHasADotOrAQuoteOrASpaceAtAnEnd(string name, string expected)
        => Assert.AreEqual(expected, SqlIdentifiers.KeyPart(name));

    [TestMethod]
    public void NamesThatJoinedToTheSameTextHaveTwoKeys()
    {
        Assert.AreEqual("\"a.b\".c", SqlIdentifiers.JoinKey("a.b", "c"));
        Assert.AreEqual("a.\"b.c\"", SqlIdentifiers.JoinKey("a", "b.c"));
        Assert.AreNotEqual(SqlIdentifiers.JoinKey("public", " t"), SqlIdentifiers.JoinKey("public", "t"));
    }

    [TestMethod]
    [DataRow("a", "b.c", " d ")]
    [DataRow("public", "t", "x")]
    [DataRow("s", "say \"hi\"", "x")]
    [DataRow("Sales", "Orders", "my col")]
    public void AKeySplitsBackIntoItsNames(string schema, string table, string column)
        => CollectionAssert.AreEqual(new[] { schema, table, column }, SqlIdentifiers.SplitKey(SqlIdentifiers.JoinKey(schema, table, column)).ToArray());

    [TestMethod]
    public void AKeysLastNameIsSplitOffAtTheLastDotOutsideQuotes()
    {
        Assert.IsTrue(SqlIdentifiers.TrySplitLastKeyPart("a.\"b.c\".\"x.y\"", out var qualifier, out var name));
        Assert.AreEqual("a.\"b.c\"", qualifier);
        Assert.AreEqual("x.y", name);
        Assert.IsFalse(SqlIdentifiers.TrySplitLastKeyPart("\"x.y\"", out _, out var bare));
        Assert.AreEqual("x.y", bare);
    }

    [TestMethod]
    public void TheParserJoinsQualifiedNamesByTheSameRule()
    {
        var tree = new PgQueryParser().Parse("""
            CREATE TABLE "a.b".c (id int);
            CREATE TABLE a."b.c" (id int);
            CREATE INDEX "i.x" ON "x.y" (id);
            """);

        var index = tree.Indexes.Single();
        Assert.AreEqual("x.y", index.TableName);
        Assert.AreEqual(2, tree.Tables.Select(static table => SqlIdentifiers.JoinKey(table.SchemaName!, table.Name)).Distinct(StringComparer.Ordinal).Count());
    }
}

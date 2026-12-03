using PgProj.Parser;

namespace PgProj.Semantics.Tests;

/// <summary>
/// G-351: an index key whose expression has a top-level <c>COLLATE</c> gets, beside its written form, the key PostgreSQL stores: the collation the key's (an
/// outer one winning), and a plain column under it a column. The written key (its expression and collation) is left as it is, since that is what is deployed.
/// </summary>
[TestClass]
public sealed class IndexKeyTopLevelCollateSemanticsTests
{
    private const string Table = "CREATE TABLE public.team (id uuid, name text);\n";

    [TestMethod]
    public void AColumnUnderACollateIsTheStoredColumnWithThatCollation()
    {
        var key = Key("((name COLLATE \"und-x-icu\"), id)");

        Assert.IsTrue(key.HasTopLevelCollate);
        Assert.AreEqual("name", key.CollatedColumnName);
        Assert.AreEqual("und-x-icu", key.CollatedCollationName);
        Assert.IsNull(key.NormalizedExpression, "A column key has no expression to compare.");
        Assert.IsNull(key.Name, "The written key is still an expression.");
        Assert.AreEqual("name COLLATE \"und-x-icu\"", key.RawExpression);
        Assert.IsNull(key.CollationName);
    }

    [TestMethod]
    public void AnExpressionUnderACollateKeepsTheExpressionWithoutIt()
    {
        var key = Key("((lower(name) COLLATE \"C\"))");
        var stored = Key("(lower(name) COLLATE \"C\")");

        Assert.IsTrue(key.HasTopLevelCollate);
        Assert.IsNull(key.CollatedColumnName);
        Assert.AreEqual("C", key.CollatedCollationName);
        Assert.AreEqual(stored.NormalizedExpression, key.NormalizedExpression);
        Assert.AreEqual("lower(name) COLLATE \"C\"", key.RawExpression);
    }

    [TestMethod]
    [DataRow("((name COLLATE \"C\") COLLATE \"POSIX\")", "POSIX")]
    [DataRow("((name COLLATE \"C\" COLLATE \"POSIX\"))", "POSIX")]
    [DataRow("((name COLLATE app.ci))", "app.ci")]
    public void TheOuterCollateWins(string written, string collation)
    {
        var sql = "CREATE SCHEMA app; CREATE COLLATION app.ci (provider = icu, locale = 'und');\n" + Table + $"CREATE INDEX team_idx ON public.team {written};";
        var key = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]).Indexes.Values.Single().KeyElements[0];

        Assert.AreEqual("name", key.CollatedColumnName);
        Assert.AreEqual(collation, key.CollatedCollationName);
    }

    [TestMethod]
    [DataRow("(name COLLATE \"C\")")]
    [DataRow("((lower(name)) COLLATE \"C\")")]
    [DataRow("((lower(name || 'x' COLLATE \"C\")))")]
    [DataRow("(name)")]
    public void AKeyWithoutATopLevelCollateIsLeftAsItWas(string written)
    {
        var key = Key(written);

        Assert.IsFalse(key.HasTopLevelCollate);
        Assert.IsNull(key.CollatedColumnName);
        Assert.IsNull(key.CollatedCollationName);
    }

    private static IndexKeyElementDefinition Key(string keys)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(Table + $"CREATE INDEX team_idx ON public.team {keys};")]).Indexes.Values.Single().KeyElements[0];
}

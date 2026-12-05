using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-355: a collation name is compared as PostgreSQL resolves it, wherever one is compared. A quoted name keeps its case (<c>app."CI"</c> is not
/// <c>app.ci</c>), and an unqualified name is the collation the search path finds, not any collation with that name.
/// </summary>
[TestClass]
public sealed class CollationNameResolutionDiffTests
{
    private const string Collations = "CREATE SCHEMA app; CREATE SCHEMA other; "
        + "CREATE COLLATION app.ci (provider = icu, locale = 'und-u-ks-level2', deterministic = false); "
        + "CREATE COLLATION app.\"CI\" (provider = icu, locale = 'und'); "
        + "CREATE COLLATION other.ci (provider = icu, locale = 'und'); ";

    private static readonly string[] AppPath = ["app", "public"];

    public static IEnumerable<object[]> Users =>
    [
        ["domain", (Func<string, string>)(c => $"CREATE DOMAIN app.d AS text COLLATE {c};")],
        ["partition key", (Func<string, string>)(c => $"CREATE TABLE app.p (n text) PARTITION BY LIST (n COLLATE {c});")],
        ["exclusion element", (Func<string, string>)(c => $"CREATE TABLE app.x (n text, CONSTRAINT x_ex EXCLUDE USING btree (n COLLATE {c} WITH =));")],
        ["index key", (Func<string, string>)(c => $"CREATE TABLE app.i (n text); CREATE INDEX i_n ON app.i (n COLLATE {c});")],
        ["column", (Func<string, string>)(c => $"CREATE TABLE app.c (n text COLLATE {c});")],
        ["composite field", (Func<string, string>)(c => $"CREATE TYPE app.pair AS (n text COLLATE {c});")],
    ];

    [TestMethod]
    [DynamicData(nameof(Users))]
    public void AQuotedNameKeepsItsCase(string what, Func<string, string> user)
        => Assert.IsTrue(Differs(user("app.\"CI\""), user("app.ci"), AppPath), what);

    [TestMethod]
    [DynamicData(nameof(Users))]
    public void AnUnqualifiedNameIsTheCollationTheSearchPathFinds(string what, Func<string, string> user)
    {
        Assert.IsFalse(Differs(user("ci"), user("app.ci"), AppPath), what + ": ci is app.ci with app on the path");
        Assert.IsTrue(Differs(user("ci"), user("other.ci"), AppPath), what + ": ci is not other.ci with app on the path");
        Assert.IsFalse(Differs(user("ci"), user("other.ci"), ["other", "public"]), what + ": ci is other.ci with other on the path");
    }

    [TestMethod]
    [DynamicData(nameof(Users))]
    public void ABuiltInCollationIsTheSameWithOrWithoutItsSchema(string what, Func<string, string> user)
        => Assert.IsFalse(Differs(user("\"C\""), user("pg_catalog.\"C\""), AppPath), what);

    [TestMethod]
    [DataRow("column", "CREATE TABLE app.c (n text COLLATE ci);")]
    [DataRow("domain", "CREATE DOMAIN app.d AS text COLLATE ci;")]
    public void TheSameNameFoundInTwoSchemasIsAChange(string what, string sql)
    {
        // Two models whose search paths find ci in different schemas: written alike, yet two collations.
        var changes = new DiffEngine().Diff(Build(Collations + sql, AppPath), Build(Collations + sql, ["other", "public"]));

        Assert.IsTrue(changes.Modified.Any(static change => change.Details.Any(static detail => detail.PropertyName is "CollationName" or "DomainCollationName")), what);
    }

    private static bool Differs(string first, string second, IReadOnlyList<string> searchPath)
    {
        var a = Build(Collations + first, searchPath);
        var b = Build(Collations + second, searchPath);
        var forward = new DiffEngine().Diff(a, b);
        var back = new DiffEngine().Diff(b, a);
        Assert.AreEqual(IsEmpty(forward), IsEmpty(back), "The comparison is the same both ways.");
        return !IsEmpty(forward);
    }

    private static bool IsEmpty(ChangeSet diff) => diff.Added.Count + diff.Removed.Count + diff.Modified.Count == 0;

    private static DatabaseModel Build(string sql, IReadOnlyList<string> searchPath)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], searchPath: searchPath);
}

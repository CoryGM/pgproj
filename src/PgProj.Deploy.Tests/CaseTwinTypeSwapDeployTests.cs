using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-408: <c>mood</c> and <c>"Mood"</c> are two types in PostgreSQL. The planned swaps of enum and composite types were keyed by node id without regard to case,
/// so when both were rebuilt in one publish they shared one entry: the first type was renamed twice, the second never moved its columns, and the script failed.
/// </summary>
[TestClass]
public sealed class CaseTwinTypeSwapDeployTests
{
    [TestMethod]
    public void TwoEnumTypesThatDifferOnlyInCaseAreEachRebuiltUnderTheirOwnColumns()
    {
        const string Old = "CREATE TYPE public.mood AS ENUM ('sad', 'ok', 'happy'); CREATE TABLE public.m (cur public.mood);"
            + " CREATE TYPE public.\"Mood\" AS ENUM ('a', 'b'); CREATE TABLE public.n (cur public.\"Mood\");";
        const string New = "CREATE TYPE public.mood AS ENUM ('sad', 'happy'); CREATE TABLE public.m (cur public.mood);"
            + " CREATE TYPE public.\"Mood\" AS ENUM ('b', 'a'); CREATE TABLE public.n (cur public.\"Mood\");";

        var sql = Statements(Old, New);

        AssertEachTypeRebuiltOnce(sql, "mood", "m");
        AssertEachTypeRebuiltOnce(sql, "Mood", "n");
    }

    [TestMethod]
    public void TwoCompositeTypesThatDifferOnlyInCaseAreEachRebuiltUnderTheirOwnColumns()
    {
        const string Old = "CREATE TYPE public.addr AS (zip varchar(5), n int); CREATE TABLE public.t1 (a public.addr);"
            + " CREATE TYPE public.\"Addr\" AS (zip varchar(5), n int); CREATE TABLE public.t2 (a public.\"Addr\");";
        const string New = "CREATE TYPE public.addr AS (zip varchar(10), n int); CREATE TABLE public.t1 (a public.addr);"
            + " CREATE TYPE public.\"Addr\" AS (zip varchar(10), n int); CREATE TABLE public.t2 (a public.\"Addr\");";

        var sql = Statements(Old, New);

        AssertEachTypeRebuiltOnce(sql, "addr", "t1");
        AssertEachTypeRebuiltOnce(sql, "Addr", "t2");
    }

    private static void AssertEachTypeRebuiltOnce(List<string> sql, string type, string table)
    {
        var all = string.Join("\n", sql);
        var rename = $"ALTER TYPE \"public\".\"{type}\" RENAME TO \"{type}_pgproj_old\";";
        Assert.AreEqual(1, sql.Count(text => text == rename), all);
        Assert.AreEqual(1, sql.Count(text => text.StartsWith($"CREATE TYPE \"public\".\"{type}\"", StringComparison.Ordinal)), all);
        Assert.AreEqual(1, sql.Count(text => text.Contains($"ALTER TABLE \"public\".\"{table}\" ALTER COLUMN", StringComparison.Ordinal)), all);
        Assert.AreEqual(1, sql.Count(text => text.Contains($"DROP TYPE \"public\".\"{type}_pgproj_old\";", StringComparison.Ordinal)), all);
    }

    private static List<string> Statements(string oldSql, string newSql)
    {
        var oldModel = Build(oldSql);
        var newModel = Build(newSql);
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));
        Assert.IsEmpty(batch.GetUnsupportedOperations());
        return batch.Operations.Select(static operation => operation.GenerateSql()).ToList();
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

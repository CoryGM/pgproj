using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-62: an explicit <c>NULL</c> and an unspecified nullability are the same to PostgreSQL, so changing between them must emit
/// nothing, while a real change between nullable and <c>NOT NULL</c> must emit the matching statement. A column in the primary key is <c>NOT NULL</c>, written
/// <c>NULL</c> or not (G-425).
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ColumnNullabilityDeployTests
{
    [TestMethod]
    [DataRow("text NULL", "text")]
    [DataRow("text", "text NULL")]
    public void ExplicitNullVersusUnspecifiedEmitsNothing(string oldDefinition, string newDefinition)
    {
        Assert.IsEmpty(Statements(oldDefinition, newDefinition), $"{oldDefinition} vs {newDefinition}");
    }

    [TestMethod]
    [DataRow("text NOT NULL", "text", "DROP NOT NULL")]
    [DataRow("text NOT NULL", "text NULL", "DROP NOT NULL")]
    [DataRow("text", "text NOT NULL", "SET NOT NULL")]
    [DataRow("text NULL", "text NOT NULL", "SET NOT NULL")]
    public void RealNullabilityChangeEmitsTheMatchingStatement(string oldDefinition, string newDefinition, string expected)
    {
        var statements = Statements(oldDefinition, newDefinition);

        Assert.HasCount(1, statements, string.Join("\n", statements));
        Assert.AreEqual($"ALTER TABLE \"public\".\"t\" ALTER COLUMN \"c\" {expected};", statements[0]);
    }

    [TestMethod]
    public void AColumnWrittenNullInThePrimaryKeyEmitsNoDropNotNull()
    {
        // G-425: PostgreSQL made the deployed column NOT NULL, and refuses DROP NOT NULL on a primary key column (42P16).
        var live = Build("create table public.t (a integer not null, c integer not null, constraint t_pkey primary key (a, c));");
        var project = Build("create table public.t (a integer, c integer null, constraint t_pkey primary key (a, c));");

        Assert.IsEmpty(Statements(live, project));
    }

    [TestMethod]
    public void ATableWithAColumnWrittenNullInThePrimaryKeyIsCreatedWithItNotNull()
    {
        var statements = Statements(Build(string.Empty), Build("create table public.t (a integer, c integer null, primary key (a, c));"));

        var create = statements.Single(static statement => statement.StartsWith("CREATE TABLE", StringComparison.Ordinal));
        StringAssert.Contains(create, "\"c\" integer NOT NULL");
    }

    private static IReadOnlyList<string> Statements(string oldDefinition, string newDefinition)
        => Statements(Build($"create table public.t (c {oldDefinition});"), Build($"create table public.t (c {newDefinition});"));

    private static IReadOnlyList<string> Statements(DatabaseModel oldModel, DatabaseModel newModel)
    {
        return new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations
            .Select(static operation => operation.GenerateSql().Trim())
            .ToArray();
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

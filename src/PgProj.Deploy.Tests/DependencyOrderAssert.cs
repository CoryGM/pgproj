using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// Plans a publish as <c>ScriptComposition</c> does (<c>ScriptGenerator.Generate(Diff(old, new), DependencyAnalyzer.Analyze(old, new))</c>) and checks
/// the order of two statements in it: a used object is created before what uses it, and what uses it is dropped before it (G-369 to G-373). The SQL
/// under test should declare the user first and the used object after it, so an order that comes only from declaration or kind order shows up.
/// </summary>
internal static class DependencyOrderAssert
{
    /// <summary>
    /// Publishing <paramref name="baseSql"/> + <paramref name="extraSql"/> over <paramref name="baseSql"/> creates the statement starting
    /// <paramref name="usedStart"/> before the one starting <paramref name="userStart"/>.
    /// </summary>
    public static void CreatedBefore(string baseSql, string extraSql, string usedStart, string userStart)
    {
        var statements = Statements(Build(baseSql), Build(baseSql + extraSql));
        AssertOrder(statements, usedStart, userStart);
    }

    /// <summary>
    /// Publishing <paramref name="baseSql"/> over <paramref name="baseSql"/> + <paramref name="extraSql"/> drops the statement starting
    /// <paramref name="userStart"/> before the one starting <paramref name="usedStart"/>.
    /// </summary>
    public static void DroppedBefore(string baseSql, string extraSql, string userStart, string usedStart)
    {
        var statements = Statements(Build(baseSql + extraSql), Build(baseSql));
        AssertOrder(statements, userStart, usedStart);
    }

    public static OperationBatch Generate(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    public static List<string> Statements(DatabaseModel oldModel, DatabaseModel newModel)
        => Generate(oldModel, newModel).Operations
            .Where(static operation => operation is not SchemaCreateOperation)
            .Select(static operation => operation.GenerateSql().Trim().Replace("\r\n", "\n", StringComparison.Ordinal))
            .ToList();

    public static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static void AssertOrder(List<string> statements, string firstStart, string secondStart)
    {
        var listing = string.Join("\n---\n", statements);
        var first = statements.FindIndex(statement => statement.StartsWith(firstStart, StringComparison.Ordinal));
        var second = statements.FindIndex(statement => statement.StartsWith(secondStart, StringComparison.Ordinal));
        Assert.IsGreaterThanOrEqualTo(0, first, $"No statement starts with {firstStart}:\n{listing}");
        Assert.IsGreaterThanOrEqualTo(0, second, $"No statement starts with {secondStart}:\n{listing}");
        Assert.IsLessThan(second, first, $"{firstStart} should come before {secondStart}:\n{listing}");
    }
}

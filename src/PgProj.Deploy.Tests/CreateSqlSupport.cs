// G-459 (package P1)
using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>What the G-459 tests of <see cref="CreateOperation"/> share: a project built from SQL, the script <c>publish</c> makes, and one object's statement.</summary>
internal static class CreateSqlSupport
{
    internal static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    internal static OperationBatch Publish(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

    /// <summary>The SQL of the operation <c>publish</c> makes for <paramref name="nodeId"/> when the project <paramref name="sql"/> is deployed to an empty database, untrimmed.</summary>
    internal static string CreateSql(string sql, string nodeId) => OperationSql(Publish(DatabaseModel.Empty, Build(sql)), nodeId);

    /// <summary>The SQL of the one operation for <paramref name="nodeId"/> in <paramref name="batch"/>, untrimmed.</summary>
    internal static string OperationSql(OperationBatch batch, string nodeId)
    {
        var operations = batch.Operations.Where(operation => operation is not SchemaCreateOperation && string.Equals(operation.NodeId, nodeId, StringComparison.Ordinal)).ToList();
        Assert.HasCount(1, operations, string.Join("\n", batch.Operations.Select(static operation => operation.NodeId)));
        return operations[0].GenerateSql().ReplaceLineEndings("\n");
    }

    /// <summary>The whole script, statement by statement, each trimmed.</summary>
    internal static List<string> Statements(OperationBatch batch)
        => batch.Operations.Where(static operation => operation is not SchemaCreateOperation)
            .Select(static operation => operation.GenerateSql().ReplaceLineEndings("\n").Trim())
            .ToList();

    /// <summary>The statement that creates <paramref name="node"/>, a model made in code (or changed in code from one built from SQL).</summary>
    internal static string Generate(ISemanticNode node, ChangeNodeKind kind) => Operation(node, kind).GenerateSql().ReplaceLineEndings("\n");

    /// <summary>True when <c>publish</c> refuses the operation that creates <paramref name="node"/> as one it cannot write (a <c>-- TODO</c> placeholder).</summary>
    internal static bool IsRefused(ISemanticNode node, ChangeNodeKind kind)
        => new OperationBatch { Operations = [Operation(node, kind)] }.GetUnsupportedOperations().Count == 1;

    internal static CreateOperation Operation(ISemanticNode node, ChangeNodeKind kind) => new() { NodeId = "node", NodeKind = kind, Node = node };

    internal const string Note = "-- NOTE: Constraints and indexes deploy as separate ALTER TABLE/CREATE INDEX statements.";
}

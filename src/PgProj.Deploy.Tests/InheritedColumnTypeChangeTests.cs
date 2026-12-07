using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-435: a parent's change of type reaches its children, and PostgreSQL refuses it on the child. A child's own default is set aside around it, since PostgreSQL would
/// convert it with the column.
/// </summary>
[TestClass]
public sealed class InheritedColumnTypeChangeTests
{
    [TestMethod]
    public void TheParentAloneIsRetypedAndTheChildsOwnDefaultIsSetAgain()
    {
        var (oldModel, newModel) = (Build("int"), Build("bigint"));
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel));

        CollectionAssert.AreEqual(
            new[]
            {
                "ALTER TABLE ONLY \"s\".\"kid\" ALTER COLUMN \"v\" DROP DEFAULT;",
                "ALTER TABLE \"s\".\"q\" ALTER COLUMN \"v\" TYPE bigint USING \"v\"::bigint;",
                "ALTER TABLE ONLY \"s\".\"kid\" ALTER COLUMN \"v\" SET DEFAULT 4;",
            },
            batch.Operations.SelectMany(static operation => operation.GenerateSql().ReplaceLineEndings("\n").Split('\n')).Where(static line => line.StartsWith("ALTER", StringComparison.Ordinal)).ToArray());
    }

    private static DatabaseModel Build(string type) => new SemanticPipeline().Execute([new PgQueryParser().Parse(
        $"CREATE SCHEMA s; CREATE TABLE s.q (id int, v {type}); CREATE TABLE s.kid () INHERITS (s.q); ALTER TABLE ONLY s.kid ALTER COLUMN v SET DEFAULT 4;")]);
}

using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>G-442: what has an expression on a column whose type changes is rebuilt around the change; what has none, or a change of length alone, is left alone.</summary>
[TestClass]
public sealed class RetypedColumnExpressionTests
{
    [TestMethod]
    [DataRow("int", "bigint", "s.k.ck,s.t.ck,s.t_where", DisplayName = "another type")]
    [DataRow("varchar(10)", "varchar(20)", "", DisplayName = "another length")]
    public void WhatHasAnExpressionIsRebuilt(string oldType, string newType, string expected)
    {
        var (oldModel, newModel) = (Build(oldType), Build(newType));
        var operations = new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations;

        var dropped = operations.OfType<DropOperation>().Select(static operation => operation.NodeId).ToList();
        Assert.AreEqual(expected, string.Join(",", dropped.Order(StringComparer.Ordinal)));
        if (dropped.Count > 0)
        {
            // PostgreSQL refuses to drop the child's merged CHECK before the parent's.
            Assert.IsLessThan(dropped.IndexOf("s.k.ck"), dropped.IndexOf("s.t.ck"));
        }
    }

    private static DatabaseModel Build(string type) => new SemanticPipeline().Execute([new PgQueryParser().Parse($"""
        CREATE SCHEMA s;
        CREATE TABLE s.t (id int, v {type}, CONSTRAINT ck CHECK (v IS NOT NULL), CONSTRAINT other CHECK (id > 0));
        CREATE TABLE s.k (CONSTRAINT ck CHECK (v IS NOT NULL)) INHERITS (s.t);
        CREATE INDEX t_where ON s.t (id) WHERE v IS NOT NULL;
        CREATE INDEX t_plain ON s.t (v);
        """)]);
}

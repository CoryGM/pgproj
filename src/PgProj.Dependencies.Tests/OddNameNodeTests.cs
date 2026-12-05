using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Dependencies.Tests;

/// <summary>
/// G-376: a name with a dot in it, or a space at either end, is quoted in a key, so <c>"a.b".c</c> and <c>a."b.c"</c>, or <c>" t"</c> and <c>t</c>, are two
/// nodes of the graph, and what refers to one of them depends on that one.
/// </summary>
[TestClass]
public sealed class OddNameNodeTests
{
    private const string Sql = """
        CREATE SCHEMA "a.b";
        CREATE SCHEMA a;
        CREATE TABLE "a.b".c (id int PRIMARY KEY);
        CREATE TABLE a."b.c" (id int PRIMARY KEY, c_id int REFERENCES "a.b".c (id));
        CREATE TABLE public." t" (x int);
        CREATE TABLE public.t (y text);
        CREATE VIEW a."v.w" AS SELECT id FROM a."b.c";
        CREATE SEQUENCE a."seq.n" OWNED BY a."b.c".id;
        """;

    [TestMethod]
    public void TablesWhoseNamesJoinToTheSameTextAreTwoNodes()
    {
        var model = Build(Sql);

        var graph = new DependencyAnalyzer().Analyze(DatabaseModel.Empty, model);

        foreach (var key in new[] { "\"a.b\".c", "a.\"b.c\"", "public.\" t\"", "public.t" })
        {
            Assert.IsTrue(graph.Nodes.ContainsKey(key), $"{key} is not a node: {string.Join(", ", graph.Nodes.Keys)}");
        }
    }

    [TestMethod]
    public void WhatRefersToATableWithADotInItsNameDependsOnThatTable()
    {
        var model = Build(Sql);

        var graph = new DependencyAnalyzer().Analyze(DatabaseModel.Empty, model);

        var foreignKey = model.Constraints.Values.Single(static constraint => constraint.ForeignKeyReferencedTable is not null);
        CollectionAssert.Contains(graph.GetDependencies(foreignKey.Key).Select(static node => node.NodeId).ToArray(), "\"a.b\".c");
        CollectionAssert.Contains(graph.GetDependencies("a.\"v.w\"").Select(static node => node.NodeId).ToArray(), "a.\"b.c\"");
        // A table is created after the sequences it owns (G-283), so the owner is found by its quoted key.
        CollectionAssert.Contains(graph.GetDependencies("a.\"b.c\"").Select(static node => node.NodeId).ToArray(), "a.\"seq.n\"");
        Assert.AreEqual(0, graph.DetectCycles().Count);
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

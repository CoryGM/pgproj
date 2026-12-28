using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-494: a CHECK a partition repeats from its parent is the parent's, whether or not the project has an ALTER TABLE statement to fold: PostgreSQL merges the two, and the
/// partition has no constraint of its own. A table that copies the partition with LIKE still gets it.
/// </summary>
[TestClass]
public sealed class PartitionCheckCopyTests
{
    private const string Parent = "CREATE TABLE public.p (a int, c int CONSTRAINT k CHECK (c > 0)) PARTITION BY LIST (a);\n";
    private const string Copy = "CREATE TABLE public.q PARTITION OF public.p (CONSTRAINT k CHECK (c > 0)) FOR VALUES IN (1);\n";

    [TestMethod]
    [DataRow(Parent + Copy, "public.p.k", DisplayName = "no ALTER TABLE")]
    [DataRow(Parent + Copy + "CREATE TABLE public.z (a int); ALTER TABLE public.z ADD CONSTRAINT zz NOT NULL a;", "public.p.k", DisplayName = "an unrelated ALTER TABLE")]
    [DataRow("CREATE TABLE public.p (a int, c int CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE public.q PARTITION OF public.p (CONSTRAINT p_c_check CHECK (c > 0)) FOR VALUES IN (1);", "public.p.p_c_check", DisplayName = "an unnamed parent's")]
    [DataRow(Parent + "CREATE TABLE public.m PARTITION OF public.p FOR VALUES IN (1) PARTITION BY LIST (c); CREATE TABLE public.q PARTITION OF public.m (CONSTRAINT k CHECK (c > 0)) FOR VALUES IN (1);", "public.p.k", DisplayName = "a grandparent's")]
    [DataRow(Parent + "CREATE TABLE public.q PARTITION OF public.p (CONSTRAINT own CHECK (c < 9)) FOR VALUES IN (1);", "public.p.k,public.q.own", DisplayName = "the partition's own is kept")]
    [DataRow(Parent + Copy + "CREATE TABLE public.x (LIKE public.q INCLUDING CONSTRAINTS);", "public.p.k,public.x.k", DisplayName = "copied from the partition with LIKE")]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int CONSTRAINT k CHECK (c > 0)); ALTER TABLE public.p ATTACH PARTITION public.q FOR VALUES IN (1); CREATE TABLE public.x (LIKE public.q INCLUDING CONSTRAINTS);", "public.p.k,public.x.k", DisplayName = "copied from an attached partition with LIKE")]
    public void ACheckRepeatedFromTheParentIsTheParents(string sql, string constraints)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = "/a.sql" }], ["public"]);

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.AreEqual(constraints, string.Join(",", model.Constraints.Values.Select(static constraint => $"{constraint.SchemaName}.{constraint.TableName}.{constraint.Name}").Order(StringComparer.Ordinal)));
    }
}

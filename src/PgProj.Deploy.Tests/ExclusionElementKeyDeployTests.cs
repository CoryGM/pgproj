using PgProj.Dependencies;
using PgProj.Diff;
using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Deploy.Tests;

/// <summary>G-354: an exclusion element is deployed with its collation, operator class and ordering, as an index key is; they were left out.</summary>
[TestClass]
public sealed class ExclusionElementKeyDeployTests
{
    [TestMethod]
    [DataRow("n COLLATE \"C\" WITH =", "(\"n\" COLLATE \"C\" WITH =)")]
    [DataRow("n text_pattern_ops WITH =", "(\"n\" text_pattern_ops WITH =)")]
    [DataRow("(lower(n)) COLLATE \"C\" WITH =", "((lower(n)) COLLATE \"C\" WITH =)")]
    [DataRow("n DESC NULLS LAST WITH =", "(\"n\" DESC NULLS LAST WITH =)")]
    [DataRow("n WITH =", "(\"n\" WITH =)")]
    public void TheElementIsDeployedAsWritten(string element, string deployed)
    {
        var sql = Script($"CREATE TABLE public.t (id int, n text, CONSTRAINT t_ex EXCLUDE USING btree ({element}));");

        StringAssert.Contains(sql, $"EXCLUDE USING btree {deployed}", sql);
    }

    [TestMethod]
    public void AnOperatorClassIsDeployedWithItsOptions()
    {
        var sql = Script("CREATE TABLE public.t (p ltree, CONSTRAINT t_ex EXCLUDE USING gist (p gist_ltree_ops (siglen = 100) WITH =));");

        StringAssert.Contains(sql, "EXCLUDE USING gist (\"p\" gist_ltree_ops (siglen = 100) WITH =)", sql);
    }

    [TestMethod]
    public void AQuotedMixedCaseOperatorClassIsWrittenQuotedAndAPlainOneBare()
    {
        var sql = Script("CREATE TABLE public.t (id int, n text, CONSTRAINT t_ex EXCLUDE USING btree (n \"My_Ops\" WITH =)); CREATE INDEX t_idx ON public.t (n app.\"My_Ops\", id); CREATE INDEX t_plain ON public.t (n text_pattern_ops);");

        StringAssert.Contains(sql, "(\"n\" \"My_Ops\" WITH =)", sql);
        StringAssert.Contains(sql, "(\"n\" app.\"My_Ops\", \"id\")", sql);
        StringAssert.Contains(sql, "(\"n\" text_pattern_ops)", sql);
    }

    private static string Script(string sql)
    {
        var model = new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(DatabaseModel.Empty, model), new DependencyAnalyzer().Analyze(DatabaseModel.Empty, model));
        return string.Join("\n", batch.Operations.Select(static operation => operation.GenerateSql()));
    }
}

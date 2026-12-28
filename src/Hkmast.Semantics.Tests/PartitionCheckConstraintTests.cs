using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-491: a partition that is attached must have its parent's CHECK constraints, and any partition's CHECK of a parent's name must be the same one, as PostgreSQL
/// requires (each case checked on PostgreSQL 18). The attach built, and a copy was dropped from the model without a look at its expression.
/// </summary>
[TestClass]
public sealed class PartitionCheckConstraintTests
{
    private const string Parent = "CREATE TABLE public.p (a int, c int CONSTRAINT k CHECK (c > 0)) PARTITION BY LIST (a);\n";
    private const string UnnamedParent = "CREATE TABLE public.p (a int, c int CHECK (c > 0)) PARTITION BY LIST (a);\n";
    private const string Attach = "\nALTER TABLE public.p ATTACH PARTITION public.q FOR VALUES IN (1);";
    private const string Lacks = "Partition public.q of public.p: it lacks CHECK constraint k (c > 0); a table that is attached must have all its parent's CHECK constraints.";

    [TestMethod]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int);" + Attach, Lacks, DisplayName = "none")]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int CONSTRAINT other CHECK (c > 0));" + Attach, Lacks, DisplayName = "another name")]
    [DataRow(Parent + "CREATE TABLE public.q (LIKE public.p);" + Attach, Lacks, DisplayName = "LIKE without its constraints")]
    [DataRow(UnnamedParent + "CREATE TABLE public.q (a int, c int CHECK (c > 0));" + Attach, "Partition public.q of public.p: it lacks CHECK constraint p_c_check (c > 0); a table that is attached must have all its parent's CHECK constraints.", DisplayName = "both unnamed, so named otherwise")]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int CONSTRAINT k CHECK (c > 1));" + Attach, "Partition public.q of public.p: CHECK constraint k is (c > 1), but the parent's is (c > 0).", DisplayName = "another expression")]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int, CONSTRAINT k CHECK (c > 0) NO INHERIT);" + Attach, "Partition public.q of public.p: CHECK constraint k is NO INHERIT, but the parent's is not.", DisplayName = "NO INHERIT")]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int, CONSTRAINT k CHECK (c > 0) NOT ENFORCED);" + Attach, "Partition public.q of public.p: CHECK constraint k is NOT ENFORCED, but the parent's is enforced.", DisplayName = "NOT ENFORCED")]
    [DataRow(Parent + "CREATE TABLE public.q PARTITION OF public.p (CONSTRAINT k CHECK (c > 1)) FOR VALUES IN (1);", "Partition public.q of public.p: CHECK constraint k is (c > 1), but the parent's is (c > 0).", DisplayName = "PARTITION OF with another expression")]
    [DataRow("CREATE TABLE public.p (a int, c int) PARTITION BY LIST (a); ALTER TABLE public.p ADD CONSTRAINT k CHECK (c > 0); CREATE TABLE public.q (a int, c int CONSTRAINT k CHECK (c > 1));" + Attach, "Partition public.q of public.p: CHECK constraint k is (c > 1), but the parent's is (c > 0).", DisplayName = "another expression than one added by ALTER TABLE")]
    [DataRow("CREATE TABLE public.g (a int, c int CONSTRAINT k CHECK (c > 0)) PARTITION BY LIST (a); CREATE TABLE public.p PARTITION OF public.g FOR VALUES IN (1) PARTITION BY LIST (a); CREATE TABLE public.q (a int, c int);" + Attach, "Partition public.q of public.g: it lacks CHECK constraint k (c > 0); a table that is attached must have all its parent's CHECK constraints.", DisplayName = "a grandparent's")]
    public void APartitionWithoutItsParentsCheckIsRefused(string sql, string message)
    {
        var model = Build(sql);

        CollectionAssert.AreEqual(new[] { message }, model.Diagnostics.Where(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error).Select(static diagnostic => diagnostic.Message).ToArray());
    }

    [TestMethod]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int CONSTRAINT k CHECK (c > 0));" + Attach, DisplayName = "the same")]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int CONSTRAINT k CHECK (((c) > (0))));" + Attach, DisplayName = "written otherwise")]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int CONSTRAINT k CHECK (q.c > 0));" + Attach, DisplayName = "with its own table's name")]
    [DataRow(Parent + "CREATE TABLE public.q (a int, c int, CONSTRAINT k CHECK (c > 0) NOT VALID);" + Attach, DisplayName = "NOT VALID")]
    [DataRow(UnnamedParent + "CREATE TABLE public.q (a int, c int CONSTRAINT p_c_check CHECK (c > 0));" + Attach, DisplayName = "an unnamed parent's, by its generated name")]
    [DataRow(Parent + "CREATE TABLE public.q (LIKE public.p INCLUDING ALL);" + Attach, DisplayName = "LIKE with its constraints")]
    [DataRow(UnnamedParent + "CREATE TABLE public.q (LIKE public.p INCLUDING ALL);" + Attach, DisplayName = "LIKE with an unnamed one")]
    [DataRow("CREATE TABLE public.p (a int, c int) PARTITION BY LIST (a); CREATE TABLE public.q (a int, c int);" + Attach + "ALTER TABLE public.p ADD CONSTRAINT k CHECK (c > 0);", DisplayName = "added to the parent by ALTER TABLE")]
    [DataRow(Parent + "CREATE TABLE public.q PARTITION OF public.p FOR VALUES IN (1);", DisplayName = "PARTITION OF")]
    public void APartitionWithItsParentsCheckIsAccepted(string sql)
    {
        var model = Build(sql);

        Assert.IsEmpty(model.Diagnostics.Select(static diagnostic => diagnostic.Message));
        Assert.IsFalse(model.Constraints.Values.Any(static constraint => constraint.TableName == "q"), "the partition's copy is the parent's");
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = "/a.sql" }], ["public"]);
}

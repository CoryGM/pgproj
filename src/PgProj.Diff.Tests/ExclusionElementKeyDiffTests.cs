using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-354: an exclusion element is compared as an index key: another collation, operator class or ordering is a change, and the forms PostgreSQL stores
/// alike (a collation equal to the column's own, a top-level <c>COLLATE</c> in the expression, a default nulls order) are the same element.
/// </summary>
[TestClass]
public sealed class ExclusionElementKeyDiffTests
{
    [TestMethod]
    [DataRow("n COLLATE \"C\" WITH =", "n WITH =")]
    [DataRow("n COLLATE \"C\" WITH =", "n COLLATE \"POSIX\" WITH =")]
    [DataRow("n text_pattern_ops WITH =", "n WITH =")]
    [DataRow("n DESC NULLS LAST WITH =", "n WITH =")]
    [DataRow("n DESC WITH =", "n DESC NULLS LAST WITH =")]
    [DataRow("(lower(n)) COLLATE \"C\" WITH =", "(lower(n)) WITH =")]
    public void AnotherCollationOperatorClassOrOrderingIsAChange(string written, string stored)
    {
        var change = Exclusion(new DiffEngine().Diff(Build(stored), Build(written))).Single();

        Assert.IsTrue(change.Details.Any(static detail => detail.PropertyName == nameof(ConstraintDefinition.ExclusionElements)), string.Join(", ", change.Details.Select(static detail => detail.PropertyName)));
    }

    [TestMethod]
    [DataRow("n COLLATE \"C\" text_pattern_ops DESC NULLS LAST WITH =", "n COLLATE \"C\" text_pattern_ops DESC NULLS LAST WITH =")]
    [DataRow("(n COLLATE \"C\") WITH =", "n COLLATE \"C\" WITH =")]
    [DataRow("((lower(n) COLLATE \"C\")) WITH =", "lower(n) COLLATE \"C\" WITH =")]
    [DataRow("n DESC NULLS FIRST WITH =", "n DESC WITH =")]
    [DataRow("n pg_catalog.text_pattern_ops WITH =", "n text_pattern_ops WITH =")]
    public void TheFormsPostgreSqlStoresAlikeAreTheSameElement(string written, string stored)
    {
        Assert.IsEmpty(Exclusion(new DiffEngine().Diff(Build(stored), Build(written))));
        Assert.IsEmpty(Exclusion(new DiffEngine().Diff(Build(written), Build(stored))));
    }

    [TestMethod]
    public void OtherOperatorClassOptionsAreAChangeAndShownInIt()
    {
        static DatabaseModel Ltree(string options)
            => new SemanticPipeline().Execute([new PgQueryParser().Parse($"CREATE TABLE public.t (p ltree, CONSTRAINT t_ex EXCLUDE USING gist (p gist_ltree_ops ({options}) WITH =));")]);

        Assert.IsEmpty(Exclusion(new DiffEngine().Diff(Ltree("siglen = 100"), Ltree("siglen = 100"))));
        Assert.IsEmpty(Exclusion(new DiffEngine().Diff(Ltree("siglen='100'"), Ltree("siglen = 100"))), "The form PostgreSQL prints is the same option.");

        var detail = Exclusion(new DiffEngine().Diff(Ltree("siglen = 100"), Ltree("siglen = 200"))).Single().Details
            .Single(static detail => detail.PropertyName == nameof(ConstraintDefinition.ExclusionElements));
        StringAssert.Contains(detail.NewValue, "(siglen = 200)");
    }

    [TestMethod]
    public void ACollationEqualToTheColumnsOwnIsLeftOut()
    {
        // G-155, as for an index key: PostgreSQL does not print a COLLATE equal to the column's.
        const string table = "CREATE TABLE public.t (id int, n text COLLATE \"C\", CONSTRAINT t_ex EXCLUDE USING btree ({0}));";
        var project = new SemanticPipeline().Execute([new PgQueryParser().Parse(string.Format(System.Globalization.CultureInfo.InvariantCulture, table, "n COLLATE \"C\" WITH ="))]);
        var live = new SemanticPipeline().Execute([new PgQueryParser().Parse(string.Format(System.Globalization.CultureInfo.InvariantCulture, table, "n WITH ="))]);

        Assert.IsEmpty(Exclusion(new DiffEngine().Diff(live, project)));
    }

    private static ModifiedChange[] Exclusion(ChangeSet changes) => [.. changes.Modified.Where(static change => change.NodeKind == ChangeNodeKind.Constraint)];

    private static DatabaseModel Build(string element)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse($"CREATE TABLE public.t (id int, n text, CONSTRAINT t_ex EXCLUDE USING btree ({element}));")]);
}

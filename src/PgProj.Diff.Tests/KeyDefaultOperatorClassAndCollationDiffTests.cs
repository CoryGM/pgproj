using PgProj.Parser;
using PgProj.Semantics;

namespace PgProj.Diff.Tests;

/// <summary>
/// G-354, for index keys and exclusion elements alike: PostgreSQL leaves out a key's operator class when it is the default for the key's type, so a project key
/// that writes a class is compared with the class the live key uses; and it prints a built-in collation without its schema, so <c>pg_catalog."C"</c> is <c>"C"</c>.
/// </summary>
[TestClass]
public sealed class KeyDefaultOperatorClassAndCollationDiffTests
{
    [TestMethod]
    [DataRow("CREATE INDEX t_idx ON public.t (n text_ops);", "CREATE INDEX t_idx ON public.t (n);", "text_ops")]
    [DataRow("CREATE INDEX t_idx ON public.t (n pg_catalog.text_ops);", "CREATE INDEX t_idx ON public.t (n);", "text_ops")]
    [DataRow("CREATE INDEX t_idx ON public.t USING gist (r range_ops);", "CREATE INDEX t_idx ON public.t USING gist (r);", "range_ops")]
    [DataRow("ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING btree (n text_ops WITH =);", "ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING btree (n WITH =);", "text_ops")]
    [DataRow("ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING gist (r range_ops WITH &&);", "ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING gist (r WITH &&);", "range_ops")]
    [DataRow("CREATE INDEX t_idx ON public.t USING gist (id gist_int4_ops);", "CREATE INDEX t_idx ON public.t USING gist (id);", "extensions.gist_int4_ops")]
    public void AClassWrittenOutIsTheSameAsTheDefaultTheLiveKeyUses(string written, string stored, string inUse)
    {
        Assert.IsEmpty(Changes(new DiffEngine().Diff(Live(stored, inUse), Build(written))));
        Assert.IsEmpty(Changes(new DiffEngine().Diff(Build(written), Live(stored, inUse))));
    }

    [TestMethod]
    [DataRow("CREATE INDEX t_idx ON public.t (id oid_ops);", "CREATE INDEX t_idx ON public.t (id);", "int4_ops")]
    [DataRow("CREATE INDEX t_idx ON public.t (n text_pattern_ops);", "CREATE INDEX t_idx ON public.t (n);", "text_ops")]
    [DataRow("ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING btree (n bpchar_ops WITH =);", "ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING btree (n WITH =);", "text_ops")]
    [DataRow("CREATE INDEX t_idx ON public.t USING gist (id other.gist_int4_ops);", "CREATE INDEX t_idx ON public.t USING gist (id);", "extensions.gist_int4_ops")]
    public void AClassTheLiveKeyDoesNotUseIsStillAChange(string written, string stored, string inUse)
    {
        // oid_ops is btree's default for oid, not for the int4 column: a different index, though both classes are defaults of their access method.
        Assert.IsNotEmpty(Changes(new DiffEngine().Diff(Live(stored, inUse), Build(written))));
    }

    [TestMethod]
    public void WithoutALiveModelTheNamesAloneAreCompared()
    {
        Assert.IsNotEmpty(Changes(new DiffEngine().Diff(Build("CREATE INDEX t_idx ON public.t (n);"), Build("CREATE INDEX t_idx ON public.t (n text_ops);"))));
    }

    [TestMethod]
    [DataRow("CREATE INDEX t_idx ON public.t (n COLLATE pg_catalog.\"C\");", "CREATE INDEX t_idx ON public.t (n COLLATE \"C\");")]
    [DataRow("CREATE INDEX t_idx ON public.t ((lower(n)) COLLATE pg_catalog.\"C\");", "CREATE INDEX t_idx ON public.t (lower(n) COLLATE \"C\");")]
    [DataRow("CREATE INDEX t_idx ON public.t ((n COLLATE pg_catalog.\"C\"));", "CREATE INDEX t_idx ON public.t (n COLLATE \"C\");")]
    [DataRow("ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING btree (n COLLATE pg_catalog.\"C\" WITH =);", "ALTER TABLE public.t ADD CONSTRAINT t_ex EXCLUDE USING btree (n COLLATE \"C\" WITH =);")]
    public void ABuiltInCollationWrittenWithItsSchemaIsTheSameCollation(string written, string stored)
    {
        Assert.IsEmpty(Changes(new DiffEngine().Diff(Build(stored), Build(written))));
        Assert.IsEmpty(Changes(new DiffEngine().Diff(Build(written), Build(stored))));
    }

    [TestMethod]
    public void AnotherCollationIsStillAChange()
    {
        Assert.IsNotEmpty(Changes(new DiffEngine().Diff(Build("CREATE INDEX t_idx ON public.t (n COLLATE \"C\");"), Build("CREATE INDEX t_idx ON public.t (n COLLATE pg_catalog.\"POSIX\");"))));
    }

    private static ModifiedChange[] Changes(ChangeSet changes)
        => [.. changes.Modified.Where(static change => change.NodeKind is ChangeNodeKind.Index or ChangeNodeKind.Constraint)];

    // A model as the live read gives it: each key carries the class it uses (G-354).
    private static DatabaseModel Live(string sql, string inUse)
    {
        var model = Build(sql);
        model.Indexes = model.Indexes.ToDictionary(static pair => pair.Key, pair => pair.Value with { KeyElements = [.. pair.Value.KeyElements.Select(element => element with { ServerOperatorClassName = inUse })] }, SqlIdentifiers.NameComparer);
        model.Constraints = model.Constraints.ToDictionary(static pair => pair.Key, pair => pair.Value with { ExclusionElements = [.. pair.Value.ExclusionElements.Select(element => element with { ServerOperatorClassName = inUse })] }, SqlIdentifiers.NameComparer);
        return model;
    }

    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse("CREATE TABLE public.t (id int, n text, r int4range);\n" + sql)]);
}

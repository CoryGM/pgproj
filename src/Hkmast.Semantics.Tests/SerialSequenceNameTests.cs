using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-476: a serial's or an identity's sequence is named as PostgreSQL names it, stepping past any relation of the schema with the name (a sequence, a table, a
/// view, an index, a key's index, a composite type, or another serial's sequence), and a serial's default names the sequence chosen. A sequence already called
/// <c>t_a_seq</c> was taken as the serial's, so the serial had none of its own.
/// </summary>
[TestClass]
public sealed class SerialSequenceNameTests
{
    private static DatabaseModel Build(string sql)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)], ["public"]);

    private static string Default(DatabaseModel model, string table, string column)
        => model.Tables[table].Columns.Single(candidate => candidate.Name == column).RawDefaultExpression!;

    [TestMethod]
    [DataRow("CREATE SEQUENCE public.t_a_seq INCREMENT BY 5; CREATE TABLE public.t (a serial);")]
    [DataRow("CREATE TABLE public.t (a serial); CREATE SEQUENCE public.t_a_seq INCREMENT BY 5;")]
    public void ASequenceWithTheNameIsLeftAloneAndTheSerialGetsSeq1(string sql)
    {
        var model = Build(sql);

        Assert.IsEmpty(model.Diagnostics, string.Join(" | ", model.Diagnostics.Select(static diagnostic => diagnostic.Message)));
        var own = model.Sequences["public.t_a_seq"];
        Assert.AreEqual("5", own.IncrementBy);
        Assert.IsNull(own.OwnedByTable);
        var serial = model.Sequences["public.t_a_seq1"];
        Assert.AreEqual("public.t", serial.OwnedByTable);
        Assert.AreEqual("a", serial.OwnedByColumn);
        Assert.AreEqual("1", serial.IncrementBy);
        Assert.AreEqual("nextval('public.t_a_seq1'::regclass)", Default(model, "public.t", "a"));
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.t_a_seq (x int);")]
    [DataRow("CREATE TABLE public.b (x int); CREATE VIEW public.t_a_seq AS SELECT x FROM public.b;")]
    [DataRow("CREATE TABLE public.b (x int); CREATE INDEX t_a_seq ON public.b (x);")]
    [DataRow("CREATE TABLE public.b (x int, CONSTRAINT t_a_seq PRIMARY KEY (x));")]
    [DataRow("CREATE TYPE public.t_a_seq AS (x int);")]
    public void AnyRelationWithTheNameStepsPastIt(string other)
    {
        var model = Build(other + " CREATE TABLE public.t (a serial);");

        Assert.IsTrue(model.Sequences.ContainsKey("public.t_a_seq1"), string.Join(", ", model.Sequences.Keys));
        Assert.AreEqual("nextval('public.t_a_seq1'::regclass)", Default(model, "public.t", "a"));
    }

    [TestMethod]
    public void TwoSerialsWithOneNameGetSeqAndSeq1InOrder()
    {
        var model = Build("CREATE TABLE public.t (a_b serial); CREATE TABLE public.t_a (b serial);");

        Assert.AreEqual("public.t", model.Sequences["public.t_a_b_seq"].OwnedByTable);
        Assert.AreEqual("public.t_a", model.Sequences["public.t_a_b_seq1"].OwnedByTable);
        Assert.AreEqual("nextval('public.t_a_b_seq1'::regclass)", Default(model, "public.t_a", "b"));
    }

    [TestMethod]
    public void AnIdentitysSequenceStepsPastTheNameToo()
    {
        var model = Build("CREATE SEQUENCE public.t_a_seq; CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY);");

        Assert.IsTrue(model.Sequences["public.t_a_seq1"].IsIdentityOwned);
        Assert.IsFalse(model.Sequences["public.t_a_seq"].IsIdentityOwned);
    }

    [TestMethod]
    public void AQuotedNameKeepsItsCase()
    {
        var model = Build("CREATE TABLE public.\"Big\" (\"A\" serial); CREATE SEQUENCE public.\"Big_A_seq\";");

        Assert.AreEqual("public.Big", model.Sequences["public.Big_A_seq1"].OwnedByTable);
        Assert.AreEqual("nextval('public.\"Big_A_seq1\"'::regclass)", Default(model, "public.Big", "A"));
    }

    [TestMethod]
    public void ALongNameIsClippedAsPostgreSqlClipsIt()
    {
        var model = Build("CREATE TABLE public.abcdefghijabcdefghijabcdefghijabcdefghij (klmnopqrstklmnopqrstklmnopqrst serial);");

        const string Name = "abcdefghijabcdefghijabcdefghi_klmnopqrstklmnopqrstklmnopqrs_seq";
        Assert.IsTrue(model.Sequences.ContainsKey("public." + Name), string.Join(", ", model.Sequences.Keys));
        Assert.AreEqual($"nextval('public.{Name}'::regclass)", Default(model, "public.abcdefghijabcdefghijabcdefghijabcdefghij", "klmnopqrstklmnopqrstklmnopqrst"));
    }

    [TestMethod]
    public void AnUnqualifiedTableKeepsItsUnqualifiedDefault()
        => Assert.AreEqual("nextval('t_a_seq'::regclass)", Default(Build("CREATE TABLE t (a serial);"), "public.t", "a"));
}

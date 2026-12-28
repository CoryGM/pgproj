namespace Hkmast.Parser.Tests;

/// <summary>G-476: the name PostgreSQL's <c>ChooseRelationName(table, column, "seq")</c> gives a serial's or an identity's sequence, and the serial's default for it.</summary>
[TestClass]
public sealed class GeneratedSequenceNamesTests
{
    private const string LongTable = "abcdefghijabcdefghijabcdefghijabcdefghij";
    private const string LongColumn = "klmnopqrstklmnopqrstklmnopqrst";

    [TestMethod]
    public void TheFirstNameIsTableColumnSeq()
        => Assert.AreEqual("t_a_seq", GeneratedSequenceNames.First("t", "a"));

    [TestMethod]
    public void ALongNameIsClippedTo63BytesTheLongerPartFirst()
    {
        var name = GeneratedSequenceNames.First(LongTable, LongColumn);

        Assert.AreEqual("abcdefghijabcdefghijabcdefghi_klmnopqrstklmnopqrstklmnopqrs_seq", name, "PostgreSQL 18 gives this name");
        Assert.AreEqual(63, name.Length);
    }

    [TestMethod]
    public void ATakenNameStepsToSeq1ThenSeq2()
    {
        var taken = new HashSet<string>(StringComparer.Ordinal) { "t_a_seq", "t_a_seq1" };

        Assert.AreEqual("t_a_seq2", GeneratedSequenceNames.Choose("t", "a", taken.Contains));
    }

    [TestMethod]
    public void ANumberedLongNameIsClippedAgainToFit()
    {
        var first = GeneratedSequenceNames.First(LongTable, LongColumn);

        Assert.AreEqual("abcdefghijabcdefghijabcdefghi_klmnopqrstklmnopqrstklmnopqr_seq1", GeneratedSequenceNames.Choose(LongTable, LongColumn, name => name == first), "PostgreSQL 18 gives this name");
    }

    [TestMethod]
    [DataRow("public", "t_a_seq", "nextval('public.t_a_seq'::regclass)")]
    [DataRow(null, "t_a_seq", "nextval('t_a_seq'::regclass)")]
    [DataRow("public", "Big_A_seq", "nextval('public.\"Big_A_seq\"'::regclass)")]
    [DataRow("public", "o'k_seq", "nextval('public.\"o''k_seq\"'::regclass)")]
    public void TheSerialDefaultNamesTheSequenceQuotedOnlyWhenItMustBe(string? schema, string sequence, string expected)
        => Assert.AreEqual(expected, GeneratedSequenceNames.SerialDefault(schema, sequence));

    [TestMethod]
    [DataRow("nextval('public.t_a_seq'::regclass)", "nextval('public.t_a_seq1'::regclass)")]
    [DataRow("nextval('t_a_seq'::regclass)", "nextval('t_a_seq1'::regclass)")]
    public void ARenameKeepsTheSchemaAsWritten(string before, string after)
        => Assert.AreEqual(after, GeneratedSequenceNames.RenameInSerialDefault(before, "t_a_seq", "t_a_seq1"));

    [TestMethod]
    public void ARenameOfAQuotedNameQuotesTheNewOne()
        => Assert.AreEqual("nextval('public.\"Big_A_seq1\"'::regclass)", GeneratedSequenceNames.RenameInSerialDefault("nextval('public.\"Big_A_seq\"'::regclass)", "Big_A_seq", "Big_A_seq1"));

    [TestMethod]
    public void ADefaultThatDoesNotNameTheSequenceIsLeftAlone()
        => Assert.AreEqual("nextval('public.other'::regclass)", GeneratedSequenceNames.RenameInSerialDefault("nextval('public.other'::regclass)", "t_a_seq", "t_a_seq1"));
}

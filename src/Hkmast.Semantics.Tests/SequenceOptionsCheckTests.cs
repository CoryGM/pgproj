using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-485: the sequence options and <c>nextval</c> names PostgreSQL refuses are refused by <c>build</c>, in PostgreSQL's words (each message checked on
/// PostgreSQL 18). They built without a diagnostic and failed at publish.
/// </summary>
[TestClass]
public sealed class SequenceOptionsCheckTests
{
    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);

    private static string[] Errors(DatabaseModel model, string source)
        => model.Diagnostics.Where(diagnostic => diagnostic.Source == source && diagnostic.Severity == SemanticDiagnosticSeverity.Error).Select(static diagnostic => diagnostic.Message).ToArray();

    [TestMethod]
    [DataRow("INCREMENT BY 0", "INCREMENT must not be zero")]
    [DataRow("AS numeric", "sequence type must be smallint, integer, or bigint")]
    [DataRow("AS smallint MAXVALUE 40000", "MAXVALUE (40000) is out of range for sequence data type smallint")]
    [DataRow("AS smallint MINVALUE -40000", "MINVALUE (-40000) is out of range for sequence data type smallint")]
    [DataRow("MINVALUE 10 MAXVALUE 5", "MINVALUE (10) must be less than MAXVALUE (5)")]
    [DataRow("MINVALUE 5 MAXVALUE 5", "MINVALUE (5) must be less than MAXVALUE (5)")]
    [DataRow("MINVALUE 10 START 5", "START value (5) cannot be less than MINVALUE (10)")]
    [DataRow("MAXVALUE 10 START 50", "START value (50) cannot be greater than MAXVALUE (10)")]
    [DataRow("INCREMENT BY -1 START 5", "START value (5) cannot be greater than MAXVALUE (-1)")]
    [DataRow("CACHE 0", "CACHE (0) must be greater than zero")]
    public void AnOptionPostgreSqlRefusesIsAnError(string options, string reason)
    {
        // Act
        var model = Build($"CREATE SEQUENCE public.s {options};");

        // Assert
        Assert.AreEqual($"Sequence 'public.s': {reason}, so PostgreSQL would refuse it.", Errors(model, "SequenceOptionsCheck").Single());
    }

    [TestMethod]
    [DataRow("", DisplayName = "all defaults")]
    [DataRow("AS smallint", DisplayName = "smallint")]
    [DataRow("AS integer MINVALUE -5 MAXVALUE 5 START 0 CACHE 20 CYCLE", DisplayName = "every option, in range")]
    [DataRow("INCREMENT BY -1", DisplayName = "descending defaults")]
    [DataRow("AS int2 MAXVALUE 32767", DisplayName = "the type's own maximum")]
    public void OptionsPostgreSqlAcceptsAreNoError(string options)
    {
        // Act
        var model = Build($"CREATE SEQUENCE public.s {options};");

        // Assert
        Assert.IsEmpty(Errors(model, "SequenceOptionsCheck"));
    }

    [TestMethod]
    public void AnIdentityColumnsSequenceIsCheckedTooButNotForItsType()
    {
        // Act: PostgreSQL refuses INCREMENT BY 0 on an identity column as on a sequence.
        var refused = Build("CREATE TABLE public.t (a int GENERATED ALWAYS AS IDENTITY (INCREMENT BY 0));");
        var accepted = Build("CREATE TABLE public.t (a smallint GENERATED ALWAYS AS IDENTITY (MAXVALUE 100));");

        // Assert
        Assert.HasCount(1, Errors(refused, "SequenceOptionsCheck"));
        StringAssert.Contains(Errors(refused, "SequenceOptionsCheck").Single(), "INCREMENT must not be zero");
        Assert.IsEmpty(Errors(accepted, "SequenceOptionsCheck"));
    }

    [TestMethod]
    public void NextvalOfAnEmptyNameIsAnError()
    {
        // Act: PostgreSQL refuses nextval('') with invalid name syntax; it was skipped.
        var model = Build("CREATE TABLE public.t (a bigint DEFAULT nextval(''));");

        // Assert
        Assert.AreEqual(
            "Column 'public.t.a' names a sequence with an empty string (''), which PostgreSQL refuses (invalid name syntax).",
            Errors(model, "SequenceLiteralCheck").Single());
    }
}

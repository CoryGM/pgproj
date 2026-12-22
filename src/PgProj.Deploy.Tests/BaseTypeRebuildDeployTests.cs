// G-459 (package P3)
using PgProj.Diff;
using PgProj.Semantics;
using static PgProj.Deploy.Tests.GeneratorScenario;

namespace PgProj.Deploy.Tests;

/// <summary>
/// G-267: a base type dropped to be created again goes with <c>CASCADE</c>, which takes its support functions with it, old and new: none of them is dropped on its own,
/// each the new type names is created again once, before it, with the reason, and a new type's shell comes just before its own first function. What else uses the type
/// refuses the change, naming it; its own grants do not.
/// </summary>
[TestClass]
public sealed class BaseTypeRebuildDeployTests
{
    private const string Functions = """
        CREATE FUNCTION public.xint4in(cstring) RETURNS public.xint4 LANGUAGE internal IMMUTABLE STRICT AS $$int4in$$;
        CREATE FUNCTION public.xint4out(public.xint4) RETURNS cstring LANGUAGE internal IMMUTABLE STRICT AS $$int4out$$;

        """;

    private const string Receive = "CREATE FUNCTION public.xint4recv(internal) RETURNS public.xint4 LANGUAGE internal IMMUTABLE STRICT AS $$int4recv$$;\n";

    private const string Type = "CREATE TYPE public.xint4 (INTERNALLENGTH = 4, INPUT = public.xint4in, OUTPUT = public.xint4out, ALIGNMENT = int4, PASSEDBYVALUE);\n";

    private const string Wider = "CREATE TYPE public.xint4 (INTERNALLENGTH = 8, INPUT = public.xint4in, OUTPUT = public.xint4out, RECEIVE = public.xint4recv, ALIGNMENT = double, PASSEDBYVALUE);\n";

    [TestMethod]
    public void ASupportFunctionTheRebuiltTypeAddsIsCreatedOnceAndNotDropped()
    {
        var statements = Statements(Functions + Type, Functions + Receive + Wider);

        Assert.AreEqual(1, statements.Count(static statement => statement.StartsWith("CREATE OR REPLACE FUNCTION \"public\".\"xint4recv\"", StringComparison.Ordinal)), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("DROP FUNCTION", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void AFunctionTheRebuiltTypeNamesFromNowOnGoesWithTheCascadeAndIsCreatedAgainWithItsReason()
    {
        var batch = Batch(Functions + Receive + Type, Functions + Receive + Wider);
        var statements = Statements(batch);

        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("DROP FUNCTION", StringComparison.Ordinal)), Show(statements));
        Assert.AreEqual(
            "public.xint4recv(internal) is recreated: its base type public.xint4 is dropped and created again, and its functions with it.",
            ReasonOf(batch, "CREATE OR REPLACE FUNCTION \"public\".\"xint4recv\""));
        var drop = IndexOf(statements, "DO $pgproj$");
        var receive = IndexOf(statements, "CREATE OR REPLACE FUNCTION \"public\".\"xint4recv\"");
        var type = IndexOf(statements, "CREATE TYPE public.xint4 (");
        Assert.IsTrue(drop >= 0 && drop < receive && receive < type, Show(statements));
    }

    [TestMethod]
    public void AFunctionTheRebuiltTypeNoLongerNamesAndTheProjectRemovesGoesWithTheCascade()
    {
        var statements = Statements(Functions + Receive + Wider.Replace("INTERNALLENGTH = 8", "INTERNALLENGTH = 4", StringComparison.Ordinal),
            Functions + Type.Replace("INTERNALLENGTH = 4", "INTERNALLENGTH = 8", StringComparison.Ordinal));

        Assert.IsTrue(statements.Any(static statement => statement.StartsWith("DROP TYPE \"public\".\"xint4\" CASCADE;", StringComparison.Ordinal)
            || statement.Contains("\nDROP TYPE \"public\".\"xint4\" CASCADE;", StringComparison.Ordinal)), Show(statements));
        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("DROP FUNCTION", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void ATypeAndItsFunctionsInAnotherSchemaAreRebuiltTogether()
    {
        var inSchema = "CREATE SCHEMA s;\n" + (Functions + Type).Replace("public.", "s.", StringComparison.Ordinal);

        var statements = Statements(inSchema, inSchema.Replace("INTERNALLENGTH = 4", "INTERNALLENGTH = 8", StringComparison.Ordinal).Replace("ALIGNMENT = int4", "ALIGNMENT = double", StringComparison.Ordinal));

        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("DROP FUNCTION", StringComparison.Ordinal)), Show(statements));
        var input = IndexOf(statements, "CREATE OR REPLACE FUNCTION \"s\".\"xint4in\"");
        var type = IndexOf(statements, "CREATE TYPE s.xint4 (");
        Assert.IsTrue(input >= 0 && input < type, Show(statements));
    }

    [TestMethod]
    public void AChangeToAnOptionSetChangesAndOneItCannotIsARebuild()
    {
        var statements = Statements(Functions + Receive + Type, Functions + Receive + Type.Replace("INTERNALLENGTH = 4", "INTERNALLENGTH = 8, RECEIVE = public.xint4recv", StringComparison.Ordinal)
            .Replace("ALIGNMENT = int4", "ALIGNMENT = double", StringComparison.Ordinal));

        Assert.IsFalse(statements.Any(static statement => statement.StartsWith("ALTER TYPE", StringComparison.Ordinal)), Show(statements));
        Assert.IsTrue(statements.Any(static statement => statement.Contains("DROP TYPE \"public\".\"xint4\" CASCADE;", StringComparison.Ordinal)), Show(statements));
    }

    [TestMethod]
    public void ARebuiltTypesOwnGrantDoesNotRefuseTheChange()
    {
        const string Grant = "GRANT USAGE ON TYPE public.xint4 TO PUBLIC;\n";

        var batch = Batch(Functions + Type + Grant, Functions + Type.Replace("INTERNALLENGTH = 4", "INTERNALLENGTH = 8", StringComparison.Ordinal).Replace("ALIGNMENT = int4", "ALIGNMENT = double", StringComparison.Ordinal) + Grant);

        Assert.IsEmpty(Refusals(batch), Show(Refusals(batch)));
        Assert.IsTrue(Statements(batch).Any(static statement => statement.Contains("DROP TYPE \"public\".\"xint4\" CASCADE;", StringComparison.Ordinal)), Show(Statements(batch)));
    }

    [TestMethod]
    [DataRow("CREATE TABLE public.t (v public.xint4);", "public.t uses it")]
    [DataRow("CREATE TABLE public.t (v public.xint4); CREATE TABLE public.u (v public.xint4);", "public.t, public.u use it")]
    public void AChangeWhileSomethingUsesTheTypeIsRefusedNamingWhatUsesIt(string users, string named)
    {
        var batch = Batch(Functions + Type + users, Functions + Type.Replace("INTERNALLENGTH = 4", "INTERNALLENGTH = 8", StringComparison.Ordinal) + users);

        Assert.AreEqual(
            "The base type public.xint4 changes an option that PostgreSQL cannot change in place (ALTER TYPE ... SET changes only RECEIVE, SEND, TYPMOD_IN, TYPMOD_OUT, ANALYZE, SUBSCRIPT, and STORAGE), "
                + $"so it would have to be dropped and created again with its functions, and {named}. "
                + "pgproj does not rebuild what uses a base type: change those objects first, or make the change by hand.",
            Refusals(batch).Single());
    }

    [TestMethod]
    public void EachNewTypesShellComesJustBeforeItsOwnFirstFunction()
    {
        var second = (Functions + Type).Replace("xint4", "yint8", StringComparison.Ordinal);

        var statements = Statements(DatabaseModel.Empty, Build(Functions + Type + second));

        foreach (var name in new[] { "xint4", "yint8" })
        {
            var shell = statements.IndexOf($"CREATE TYPE \"public\".\"{name}\";");
            Assert.IsGreaterThanOrEqualTo(0, shell, Show(statements));
            Assert.StartsWith($"CREATE OR REPLACE FUNCTION \"public\".\"{name}", statements[shell + 1], Show(statements));
        }
    }

    [TestMethod]
    public void AShellIsWrittenWithItsNameQuotedAndItsSchemaWhenItHasOne()
    {
        Assert.AreEqual("CREATE TYPE \"x\"\"y\";", new BaseTypeShellOperation { NodeId = "x\"y", NodeKind = ChangeNodeKind.Type, SchemaName = null, TypeName = "x\"y" }.GenerateSql());
        Assert.AreEqual("CREATE TYPE \"s\".\"t\";", new BaseTypeShellOperation { NodeId = "s.t", NodeKind = ChangeNodeKind.Type, SchemaName = "s", TypeName = "t" }.GenerateSql());
    }
}

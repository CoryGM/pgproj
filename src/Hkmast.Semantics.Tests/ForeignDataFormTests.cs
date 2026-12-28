// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// The forms a foreign data option takes (G-132, G-336): compared, as SQL, and kept from a variable's slot; the order of a node's options as compared; the kinds'
/// names; and what <see cref="ForeignTableCheckPass"/> refuses on a foreign table in a project that has ordinary tables too (G-133).
/// </summary>
[TestClass]
public sealed class ForeignDataFormTests
{
    private const string Server = "CREATE FOREIGN DATA WRAPPER w; CREATE SERVER remote FOREIGN DATA WRAPPER w; ";

    [TestMethod]
    public void AnOptionIsComparedByItsValueUnlessItIsAVariableOrAPassword()
    {
        Assert.AreEqual("host=db", new ForeignOptionDefinition("host", "db", null).Comparable);
        Assert.AreEqual("host=<not compared>", new ForeignOptionDefinition("host", null, "db_host").Comparable);
        Assert.AreEqual("password=<not compared>", new ForeignOptionDefinition("password", "x", null).Comparable);
    }

    [TestMethod]
    public void AnOptionsValueIsQuotedAsSqlAndAVariableNamedAsOne()
    {
        Assert.AreEqual("'it''s'", new ForeignOptionDefinition("note", "it's", null).ValueSql);
        Assert.AreEqual("''", new ForeignOptionDefinition("note", null, null).ValueSql);
        Assert.AreEqual(":'pw'", new ForeignOptionDefinition("password", null, "pw").ValueSql);
    }

    [TestMethod]
    public void AVariablesSlotKeepsNoValue()
    {
        var model = Build(Server + "CREATE USER MAPPING FOR app SERVER remote OPTIONS (user 'u', password :'pw');");

        var options = model.UserMappings.Values.Single().Options;
        Assert.AreEqual("u", options.Single(static option => option.Name == "user").Value);
        var password = options.Single(static option => option.Name == "password");
        Assert.IsNull(password.Value);
        Assert.AreEqual("pw", password.Variable);
    }

    [TestMethod]
    public void ANodesOptionsAreComparedInNameOrder()
    {
        var server = Build(Server.Replace("remote FOREIGN DATA WRAPPER w;", "remote FOREIGN DATA WRAPPER w OPTIONS (port '5432', host 'db');", StringComparison.Ordinal)).ForeignServers.Values.Single();

        CollectionAssert.AreEqual(new[] { "host=db", "port=5432" }, server.ComparableOptions.ToArray());
    }

    [TestMethod]
    public void EachForeignDataKindHasItsOwnName()
    {
        var model = Build(Server + "CREATE USER MAPPING FOR app SERVER remote;");

        Assert.AreEqual("ForeignDataWrapper", model.ForeignDataWrappers.Values.Single().Kind);
        Assert.AreEqual("ForeignServer", model.ForeignServers.Values.Single().Kind);
        Assert.AreEqual("UserMapping", model.UserMappings.Values.Single().Kind);
    }

    [TestMethod]
    public void TheDifferencesOfTwoOptionListsNameAMissingList()
    {
        Assert.AreEqual("current", Assert.ThrowsExactly<ArgumentNullException>(() => ForeignOptions.Differences(null!, [])).ParamName);
        Assert.AreEqual("desired", Assert.ThrowsExactly<ArgumentNullException>(() => ForeignOptions.Differences([], null!)).ParamName);
    }

    [TestMethod]
    public void AForeignTablesKeyIsRefusedBesideAnOrdinaryTable()
    {
        var model = Build(Server + "CREATE TABLE public.t (a integer PRIMARY KEY); CREATE INDEX t_a ON public.t (a); "
            + "CREATE FOREIGN TABLE public.ft (a integer PRIMARY KEY) SERVER remote;");

        var error = model.Diagnostics.Single(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error);
        StringAssert.Contains(error.Message, "The foreign table public.ft cannot have the primary key constraint ft_pkey");
    }

    [TestMethod]
    public void ANamedNotNullIsAllowedOnAForeignTable()
    {
        var model = Build(Server + "CREATE FOREIGN TABLE public.ft (a integer CONSTRAINT a_present NOT NULL) SERVER remote;");

        Assert.IsFalse(model.Diagnostics.Any(static diagnostic => diagnostic.Severity == SemanticDiagnosticSeverity.Error), string.Join(" | ", model.Diagnostics.Select(static d => d.Message)));
    }

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

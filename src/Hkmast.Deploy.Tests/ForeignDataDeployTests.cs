// G-459 (package P5)
using Hkmast.Dependencies;
using Hkmast.Diff;
using Hkmast.Parser;
using Hkmast.Semantics;

namespace Hkmast.Deploy.Tests;

/// <summary>
/// G-132, G-336: the SQL <c>publish</c> writes for foreign data wrappers, servers and user mappings, as each is created, dropped or changed in place, and what
/// <c>publish --apply-secrets</c> sends again to the user mappings the database has.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ForeignDataDeployTests
{
    private const string Wrapper = "CREATE FOREIGN DATA WRAPPER w;\n";
    private const string Server = "CREATE SERVER remote FOREIGN DATA WRAPPER w;\n";

    [TestMethod]
    public void ANewWrapperIsCreatedWithItsHandlerAndComment_AndAPlainOneWithNothingElse()
    {
        var statements = Statements(Build(string.Empty), Build("CREATE FOREIGN DATA WRAPPER w HANDLER h;\nCOMMENT ON FOREIGN DATA WRAPPER w IS 'it''s';\nCREATE FOREIGN DATA WRAPPER plain;\n"));

        CollectionAssert.AreEquivalent(
            new[] { "CREATE FOREIGN DATA WRAPPER \"w\" HANDLER h;\nCOMMENT ON FOREIGN DATA WRAPPER \"w\" IS 'it''s';", "CREATE FOREIGN DATA WRAPPER \"plain\";" },
            statements.ToArray(),
            string.Join("\n", statements));
    }

    [TestMethod]
    public void ANewServerIsCreatedWithItsTypeAndVersion()
    {
        var statements = Statements(Build(Wrapper), Build(Wrapper + "CREATE SERVER remote TYPE 'pg' VERSION '16' FOREIGN DATA WRAPPER w;\n"));

        CollectionAssert.AreEqual(new[] { "CREATE SERVER \"remote\" TYPE 'pg' VERSION '16' FOREIGN DATA WRAPPER \"w\";" }, statements.ToArray());
    }

    [TestMethod]
    public void ANameWithAQuoteIsQuotedAndAMappingForPublicIsNot()
    {
        var statements = Statements(Build(Wrapper), Build(Wrapper + "CREATE SERVER \"my\"\"srv\" FOREIGN DATA WRAPPER w;\nCREATE USER MAPPING FOR PUBLIC SERVER \"my\"\"srv\";\n"));

        CollectionAssert.AreEqual(
            new[] { "CREATE SERVER \"my\"\"srv\" FOREIGN DATA WRAPPER \"w\";", "CREATE USER MAPPING FOR PUBLIC SERVER \"my\"\"srv\";" },
            statements.ToArray(),
            string.Join("\n", statements));
    }

    [TestMethod]
    public void AWrapperTheProjectNoLongerHasIsDropped()
        => CollectionAssert.AreEqual(new[] { "DROP FOREIGN DATA WRAPPER \"w\";" }, Statements(Build(Wrapper), Build(string.Empty)).ToArray());

    [TestMethod]
    public void AWrappersChangedHandlerOptionsAndCommentChangeInPlace_AndItsSameValidatorIsLeft()
    {
        var statements = Statements(
            Build("CREATE FOREIGN DATA WRAPPER w HANDLER h1 VALIDATOR v;\n"),
            Build("CREATE FOREIGN DATA WRAPPER w HANDLER h2 VALIDATOR v OPTIONS (debug 'true');\nCOMMENT ON FOREIGN DATA WRAPPER w IS 'one';\n"));

        CollectionAssert.AreEqual(
            new[]
            {
                "ALTER FOREIGN DATA WRAPPER \"w\" HANDLER h2;\nALTER FOREIGN DATA WRAPPER \"w\" OPTIONS (ADD debug 'true');\nCOMMENT ON FOREIGN DATA WRAPPER \"w\" IS 'one';",
            },
            statements.ToArray(),
            string.Join("\n", statements));
    }

    [TestMethod]
    public void AWrappersChangedValidatorChangesInPlace_AndItsSameHandlerIsLeft()
        => CollectionAssert.AreEqual(
            new[] { "ALTER FOREIGN DATA WRAPPER \"w\" VALIDATOR v2;" },
            Statements(Build("CREATE FOREIGN DATA WRAPPER w HANDLER h VALIDATOR v1;\n"), Build("CREATE FOREIGN DATA WRAPPER w HANDLER h VALIDATOR v2;\n")).ToArray());

    [TestMethod]
    public void AWrappersRemovedHandlerValidatorAndCommentAreTakenAway()
    {
        var statements = Statements(
            Build("CREATE FOREIGN DATA WRAPPER w HANDLER h VALIDATOR v;\nCOMMENT ON FOREIGN DATA WRAPPER w IS 'one';\n"),
            Build(Wrapper));

        CollectionAssert.AreEqual(
            new[] { "ALTER FOREIGN DATA WRAPPER \"w\" NO HANDLER;\nALTER FOREIGN DATA WRAPPER \"w\" NO VALIDATOR;\nCOMMENT ON FOREIGN DATA WRAPPER \"w\" IS NULL;" },
            statements.ToArray(),
            string.Join("\n", statements));
    }

    [TestMethod]
    public void AServersVersionOptionsAndCommentChangeInPlace()
    {
        var statements = Statements(
            Build(Wrapper + "CREATE SERVER remote VERSION '1' FOREIGN DATA WRAPPER w;\n"),
            Build(Wrapper + "CREATE SERVER remote VERSION '2' FOREIGN DATA WRAPPER w OPTIONS (host 'h');\nCOMMENT ON SERVER remote IS 'one';\n"));

        CollectionAssert.AreEqual(
            new[] { "ALTER SERVER \"remote\" VERSION '2';\nALTER SERVER \"remote\" OPTIONS (ADD host 'h');\nCOMMENT ON SERVER \"remote\" IS 'one';" },
            statements.ToArray(),
            string.Join("\n", statements));
    }

    [TestMethod]
    public void AMappingsChangedOptionChangesInPlace()
    {
        var statements = Statements(
            Build(Wrapper + Server + "CREATE USER MAPPING FOR app_user SERVER remote OPTIONS (user 'a');\n"),
            Build(Wrapper + Server + "CREATE USER MAPPING FOR app_user SERVER remote OPTIONS (user 'b');\n"));

        CollectionAssert.AreEqual(new[] { "ALTER USER MAPPING FOR \"app_user\" SERVER \"remote\" OPTIONS (SET user 'b');" }, statements.ToArray());
    }

    [TestMethod]
    public void ApplySecretsSetsAnOptionTheMappingHasAndAddsOneItHasNot()
    {
        var current = Build(Wrapper + Server + "CREATE USER MAPPING FOR app_user SERVER remote OPTIONS (user 'u', password 'old');\n").UserMappings.Values.Single();
        var desired = Build(Wrapper + Server + "CREATE USER MAPPING FOR app_user SERVER remote OPTIONS (user 'u', password :'pw', sslkey :'key');\n").UserMappings.Values.Single();

        Assert.AreEqual(
            "ALTER USER MAPPING FOR \"app_user\" SERVER \"remote\" OPTIONS (SET password :'pw', ADD sslkey :'key');",
            ForeignDataSql.ApplySecrets(current, desired, null));
    }

    private const string TwoMappings = Wrapper + Server
        + "CREATE USER MAPPING FOR b_user SERVER remote OPTIONS (user 'b', password :'b_pw');\n"
        + "CREATE USER MAPPING FOR a_user SERVER remote OPTIONS (user 'a', password :'a_pw');\n";

    private const string TwoLiveMappings = Wrapper + Server
        + "CREATE USER MAPPING FOR b_user SERVER remote OPTIONS (user 'b', password 'x');\n"
        + "CREATE USER MAPPING FOR a_user SERVER remote OPTIONS (user 'a', password 'x');\n";

    [TestMethod]
    public void ApplySecretsSendsEveryMappingThatExistsItsSecretsInOrder()
        => CollectionAssert.AreEqual(
            new[]
            {
                "ALTER USER MAPPING FOR \"a_user\" SERVER \"remote\" OPTIONS (SET password :'a_pw');",
                "ALTER USER MAPPING FOR \"b_user\" SERVER \"remote\" OPTIONS (SET password :'b_pw');",
            },
            ApplySecrets(Build(TwoLiveMappings), Build(TwoMappings), []));

    [TestMethod]
    public void ApplySecretsWithANameSendsOnlyTheMappingThatUsesIt()
        => CollectionAssert.AreEqual(
            new[] { "ALTER USER MAPPING FOR \"b_user\" SERVER \"remote\" OPTIONS (SET password :'b_pw');" },
            ApplySecrets(Build(TwoLiveMappings), Build(TwoMappings), ["b_pw"]));

    [TestMethod]
    public void ApplySecretsSendsAMappingForCurrentUserToTheDeployingRolesMapping()
    {
        var live = Build(Wrapper + Server + "CREATE USER MAPPING FOR deployer SERVER remote OPTIONS (user 'd');\n");
        live.ConnectedRole = "deployer";

        CollectionAssert.AreEqual(
            new[] { "ALTER USER MAPPING FOR CURRENT_USER SERVER \"remote\" OPTIONS (ADD password :'pw');" },
            ApplySecrets(live, Build(Wrapper + Server + "CREATE USER MAPPING FOR CURRENT_USER SERVER remote OPTIONS (user 'd', password :'pw');\n"), []));
    }

    [TestMethod]
    public void ApplySecretsLeavesAMappingTheScriptCreates()
    {
        // A changed wrapper drops the server and its mappings and creates them again: the new mapping is sent its secret when it is created.
        const string Other = "CREATE FOREIGN DATA WRAPPER other;\n";
        var live = Build(Other + TwoLiveMappings);
        var project = Build(Other + TwoMappings.Replace("FOREIGN DATA WRAPPER w;\n", "FOREIGN DATA WRAPPER other;\n", StringComparison.Ordinal));

        Assert.IsEmpty(ApplySecrets(live, project, []));
        Assert.IsEmpty(ApplySecrets(Build(Wrapper + Server), Build(TwoMappings), []), "New mappings.");
    }

    [TestMethod]
    public void ApplySecretsLeavesAMappingTheDatabaseDoesNotHave()
    {
        var empty = new OperationBatch { Operations = [] };

        Assert.IsEmpty(ApplySecretsOperation.For(Build(TwoMappings), Build(Wrapper + Server), empty, []));
    }

    [TestMethod]
    public void ApplySecretsRequiresEachOfItsInputs()
    {
        var model = Build(TwoMappings);
        var batch = new OperationBatch { Operations = [] };

        Assert.ThrowsExactly<ArgumentNullException>(() => ApplySecretsOperation.For(null!, model, batch, []));
        Assert.ThrowsExactly<ArgumentNullException>(() => ApplySecretsOperation.For(model, null!, batch, []));
        Assert.ThrowsExactly<ArgumentNullException>(() => ApplySecretsOperation.For(model, model, null!, []));
        Assert.ThrowsExactly<ArgumentNullException>(() => ApplySecretsOperation.For(model, model, batch, null!));
    }

    private static string[] ApplySecrets(DatabaseModel live, DatabaseModel project, IReadOnlyCollection<string> names)
    {
        var batch = new ScriptGenerator().Generate(new DiffEngine().Diff(live, project), new DependencyAnalyzer().Analyze(live, project));
        var operations = ApplySecretsOperation.For(project, live, batch, names);
        Assert.IsTrue(operations.All(static operation => operation.NodeKind == ChangeNodeKind.UserMapping));
        return operations.Select(static operation => operation.GenerateSql()).ToArray();
    }

    private static List<string> Statements(DatabaseModel oldModel, DatabaseModel newModel)
        => new ScriptGenerator().Generate(new DiffEngine().Diff(oldModel, newModel), new DependencyAnalyzer().Analyze(oldModel, newModel)).Operations
            .Where(static operation => operation is not SchemaCreateOperation)
            .Select(static operation => operation.GenerateSql().Replace("\r\n", "\n", StringComparison.Ordinal).Trim())
            .ToList();

    private static DatabaseModel Build(string sql) => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql)]);
}

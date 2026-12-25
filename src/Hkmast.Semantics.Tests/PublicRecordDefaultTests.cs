// G-460 (package P7)
namespace Hkmast.Semantics.Tests;

/// <summary>
/// What the public definition records hold when a property is not given (the engine's callers make them too): PostgreSQL's own defaults, as each property's
/// documentation states them, and each kind's name.
/// </summary>
[TestClass]
public sealed class PublicRecordDefaultTests
{
    [TestMethod]
    public void ACastIsAnExplicitFunctionCastByDefault()
    {
        var cast = new CastDefinition("cast:(int4 AS public.t)", "cast:(int4 AS public.t)");

        Assert.AreEqual("function", cast.Method);
        Assert.AreEqual("explicit", cast.Context);
    }

    [TestMethod]
    public void ACollationIsADeterministicLibcCollationByDefault()
    {
        var collation = new CollationDefinition("public.c", "c");

        Assert.AreEqual("Collation", collation.Kind);
        Assert.AreEqual("libc", collation.Provider);
        Assert.IsTrue(collation.IsDeterministic);
    }

    [TestMethod]
    public void AnEventTriggerIsEnabledByDefault()
        => Assert.AreEqual("O", new EventTriggerDefinition("event trigger:audit", "audit").EnabledMode);

    [TestMethod]
    public void APolicyIsAPermissivePolicyForEveryCommandAndEveryRoleByDefault()
    {
        var policy = new PolicyDefinition("public.t.p", "p", "public", "t");

        Assert.AreEqual("all", policy.Command);
        Assert.IsTrue(policy.IsPermissive);
        CollectionAssert.AreEqual(new[] { "PUBLIC" }, policy.Roles.ToArray());
        CollectionAssert.AreEqual(new[] { "PUBLIC" }, policy.NormalizedRoles.ToArray());
    }

    [TestMethod]
    public void ARuleIsOnSelectByDefault()
        => Assert.AreEqual("select", new RuleDefinition("rule:public.t.r", "r", "public", "t").Event);

    [TestMethod]
    public void ARulesKeyNamesItsRelationWhenItHasOne()
    {
        Assert.AreEqual("rule:public.t.r", RuleKeys.Create("public", "t", "r"));
        Assert.AreEqual("rule:public.r", RuleKeys.Create("public", null, "r"));
        Assert.ThrowsExactly<ArgumentException>(() => RuleKeys.Create("public", "t", ""));
    }

    [TestMethod]
    public void ASchemasKeyNeedsItsName()
    {
        Assert.AreEqual("schema-comment:app", SchemaKeys.Create("app"));
        Assert.ThrowsExactly<ArgumentException>(() => SchemaKeys.Create(""));
    }

    [TestMethod]
    public void AParserDiagnosticIsNeededForItsPlace()
        => Assert.ThrowsExactly<ArgumentNullException>(() => SemanticLocation.FromSql("a.sql", null!));

    [TestMethod]
    public void OnlyTheDiagnosticsAddedSinceTheStartWithoutAPlaceAreGivenOne()
    {
        var placed = new SemanticLocation("a.sql", 1);
        var given = new SemanticLocation("b.sql", 9);
        var diagnostics = new List<SemanticDiagnostic>
        {
            SemanticDiagnostics.Warning("before"),
            SemanticDiagnostics.Warning("placed", placed),
            SemanticDiagnostics.Warning("unplaced"),
        };

        SemanticDiagnostics.PlaceFrom(diagnostics, 1, given);

        Assert.IsNull(diagnostics[0].Location);
        Assert.AreSame(placed, diagnostics[1].Location);
        Assert.AreSame(given, diagnostics[2].Location);
    }

    [TestMethod]
    public void NoPlaceLeavesTheDiagnosticsAsTheyAre()
    {
        var diagnostics = new List<SemanticDiagnostic> { SemanticDiagnostics.Warning("unplaced") };

        SemanticDiagnostics.PlaceFrom(diagnostics, 0, null);

        Assert.IsNull(diagnostics[0].Location);
        Assert.ThrowsExactly<ArgumentNullException>(() => SemanticDiagnostics.PlaceFrom(null!, 0, null));
    }
}

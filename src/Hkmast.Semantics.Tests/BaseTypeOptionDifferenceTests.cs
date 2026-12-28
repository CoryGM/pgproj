// G-460 (package P7)
namespace Hkmast.Semantics.Tests;

/// <summary>
/// G-267: which of a base type's options differ between two definitions, each by its name, so <c>publish</c> can tell a change <c>ALTER TYPE ... SET</c> makes in
/// place from one that drops and creates the type.
/// </summary>
[TestClass]
public sealed class BaseTypeOptionDifferenceTests
{
    private static readonly BaseTypeOptionsDefinition Defaults = new();

    public static IEnumerable<object[]> OneOptionChanged =>
    [
        ["INTERNALLENGTH", Defaults with { InternalLength = 4 }],
        ["PASSEDBYVALUE", Defaults with { PassedByValue = true }],
        ["ALIGNMENT", Defaults with { Alignment = "d" }],
        ["STORAGE", Defaults with { Storage = "x" }],
        ["LIKE", Defaults with { Like = "int4" }],
        ["CATEGORY", Defaults with { Category = "N" }],
        ["PREFERRED", Defaults with { Preferred = true }],
        ["DEFAULT", Defaults with { Default = "0" }],
        ["ELEMENT", Defaults with { Element = "int4" }],
        ["DELIMITER", Defaults with { Delimiter = ";" }],
        ["COLLATABLE", Defaults with { Collatable = true }],
    ];

    [TestMethod]
    [DynamicData(nameof(OneOptionChanged))]
    public void AChangedOptionIsTheOneDifference(string option, BaseTypeOptionsDefinition changed)
    {
        CollectionAssert.AreEqual(new[] { option }, Defaults.DifferencesFrom(changed).ToArray());
        CollectionAssert.AreEqual(new[] { option }, changed.DifferencesFrom(Defaults).ToArray());
    }

    [TestMethod]
    public void TheSameOptionsHaveNoDifference()
        => Assert.IsEmpty(Defaults.DifferencesFrom(new BaseTypeOptionsDefinition()));

    [TestMethod]
    public void TheOtherDefinitionIsNeeded()
        => Assert.ThrowsExactly<ArgumentNullException>(() => Defaults.DifferencesFrom(null!));
}

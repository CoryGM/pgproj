// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// What <see cref="BuiltInFunctions.IsBuiltIn"/> takes for a built-in function's name (G-51), the schema of a reference and the severity of an unresolved one
/// (<see cref="SchemaScopeSeverity"/>, G-83), and <see cref="DefaultTablespace.Apply"/> refusing a missing model (G-153).
/// </summary>
[TestClass]
public sealed class BuiltInNameAndScopeTests
{
    [TestMethod]
    [DataRow("lower")]
    [DataRow("pg_catalog.lower")]
    [DataRow("pg_catalog . lower")]
    [DataRow("\"pg_catalog\".\"lower\"")]
    [DataRow("coalesce")]
    [DataRow("greatest")]
    [DataRow("xmlelement")]
    public void ABuiltInFunctionIsKnownByItsNameAloneOrInPgCatalog(string reference)
        => Assert.IsTrue(BuiltInFunctions.IsBuiltIn(reference));

    [TestMethod]
    [DataRow("app.lower")]
    [DataRow("db.pg_catalog.lower")]
    [DataRow("no_such_function")]
    [DataRow("  ")]
    public void AnyOtherNameIsNotABuiltInFunction(string reference)
        => Assert.IsFalse(BuiltInFunctions.IsBuiltIn(reference));

    [TestMethod]
    public void AReferencesSchemaIsItsQualifier()
    {
        Assert.IsNull(SchemaScopeSeverity.SchemaOfObjectReference(null));
        Assert.IsNull(SchemaScopeSeverity.SchemaOfObjectReference("  "));
        Assert.IsNull(SchemaScopeSeverity.SchemaOfObjectReference("t"));
        Assert.AreEqual("app", SchemaScopeSeverity.SchemaOfObjectReference("app.t"));
        Assert.IsNull(SchemaScopeSeverity.SchemaOfColumnReference(null));
        Assert.IsNull(SchemaScopeSeverity.SchemaOfColumnReference("t.c"));
        Assert.AreEqual("app", SchemaScopeSeverity.SchemaOfColumnReference("app.t.c"));
    }

    [TestMethod]
    public void TheSeverityOfAnUnresolvedReferenceNeedsAModel()
        => Assert.ThrowsExactly<ArgumentNullException>(() => SchemaScopeSeverity.ForReference(null!, "app"));

    [TestMethod]
    public void TheLenientOfTwoEqualSeveritiesIsThatSeverity()
    {
        Assert.AreEqual(SemanticDiagnosticSeverity.Error, SchemaScopeSeverity.Lenient(SemanticDiagnosticSeverity.Error, SemanticDiagnosticSeverity.Error));
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, SchemaScopeSeverity.Lenient(SemanticDiagnosticSeverity.Error, SemanticDiagnosticSeverity.Warning));
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, SchemaScopeSeverity.Lenient(SemanticDiagnosticSeverity.Warning, SemanticDiagnosticSeverity.Error));
    }

    [TestMethod]
    public void TheDefaultTablespaceNeedsAModel()
        => Assert.ThrowsExactly<ArgumentNullException>(() => DefaultTablespace.Apply(null!, "pg_default"));
}

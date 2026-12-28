// G-460 (package P7)
using Hkmast.Parser;

namespace Hkmast.Semantics.Tests;

/// <summary>
/// The comparison forms of text search names (G-149, G-228) and of built-in type spellings (G-207); a configuration copied from one of the project's is the one the
/// search path finds; an <c>ALTER</c> of a text search object the project does not declare is a warning placed at the statement; and a domain check's positional name
/// needs the domain's name.
/// </summary>
[TestClass]
public sealed class TextSearchAndTypeNameFormTests
{
    private const string Objects = "CREATE SCHEMA app; CREATE TEXT SEARCH DICTIONARY app.d (TEMPLATE = simple); CREATE TEXT SEARCH CONFIGURATION app.c (PARSER = default);";

    [TestMethod]
    public void AnUnqualifiedNameIsTheProjectsObjectOfThatKind()
    {
        var model = Build(Objects);

        Assert.AreEqual("app.d", TextSearchNames.Resolve(model, ["app"], "d", dictionary: true));
        Assert.AreEqual("app.c", TextSearchNames.Resolve(model, ["public", "app"], "c", dictionary: false));
        Assert.AreEqual("d", TextSearchNames.Resolve(model, ["app"], "d", dictionary: false));
        Assert.AreEqual("c", TextSearchNames.Resolve(model, ["app"], "c", dictionary: true));
        Assert.AreEqual("d", TextSearchNames.Resolve(model, ["public"], "d", dictionary: true), "Not on the path.");
    }

    [TestMethod]
    public void AQualifiedNameIsKeptAndANameWithADotIsQualified()
    {
        var model = Build("CREATE SCHEMA app; CREATE TEXT SEARCH CONFIGURATION app.\"x.y\" (PARSER = default);");

        Assert.AreEqual("x.y", TextSearchNames.Resolve(model, ["app"], "x.y", dictionary: false));
        Assert.AreEqual("app.\"x.y\"", TextSearchNames.Resolve(model, ["app"], "\"x.y\"", dictionary: false));
    }

    [TestMethod]
    public void ABuiltInNameIsWithoutItsCatalog()
    {
        Assert.AreEqual("simple", TextSearchNames.BuiltIn(" pg_catalog.simple "));
        Assert.AreEqual("app.t", TextSearchNames.BuiltIn("app.t"));
        Assert.AreEqual(string.Empty, TextSearchNames.BuiltIn(null));
    }

    [TestMethod]
    public void EachTextSearchKindHasItsOwnName()
    {
        var model = Build(Objects);

        Assert.AreEqual("TextSearchDictionary", model.TextSearchDictionaries.Values.Single().Kind);
        Assert.AreEqual("TextSearchConfiguration", model.TextSearchConfigurations.Values.Single().Kind);
    }

    [TestMethod]
    public void AConfigurationCopiedFromTheProjectsIsTheOneItNames()
    {
        var model = Build(Objects + " CREATE TEXT SEARCH CONFIGURATION app.copy (COPY = app.c);");

        Assert.AreEqual("app.c", model.TextSearchConfigurations.Values.Single(static c => c.Name == "copy").CopyFrom);
    }

    [TestMethod]
    public void AlteringADictionaryTheProjectDoesNotDeclareIsAWarningAtTheStatement()
    {
        var warning = Build("CREATE TABLE public.t (a int);\n\nALTER TEXT SEARCH DICTIONARY public.nosuch (StopWords = 'english');", "ts.sql")
            .Diagnostics.Single(static d => d.Source == "TextSearchDeclarations");

        Assert.AreEqual("ALTER TEXT SEARCH DICTIONARY public.nosuch: the project does not declare it, so the change is ignored.", warning.Message);
        Assert.AreEqual(SemanticDiagnosticSeverity.Warning, warning.Severity);
        Assert.AreEqual(3, warning.Location?.Line);
    }

    [TestMethod]
    [DataRow("character", "bpchar")]
    [DataRow("boolean", "bool")]
    [DataRow("timestamp with time zone", "timestamptz")]
    [DataRow("timestamp without time zone", "timestamp")]
    [DataRow("time with time zone", "timetz")]
    [DataRow("time without time zone", "time")]
    [DataRow("double precision", "float8")]
    [DataRow("real", "float4")]
    [DataRow("decimal", "numeric")]
    [DataRow("bit varying", "varbit")]
    [DataRow("pg_catalog.bit varying", "varbit")]
    public void ABuiltInTypesOtherSpellingIsItsCatalogName(string written, string catalogName)
        => Assert.AreEqual(catalogName, ColumnTypeNormalizer.NormalizeBaseType(written));

    [TestMethod]
    public void ADomainChecksPositionalNameNeedsTheDomainsName()
        => Assert.ThrowsExactly<ArgumentNullException>(() => new DomainCheckConstraintDefinition("d_check", "VALUE > 0") { IsNameGenerated = true }.HasPositionalName(null!));

    private static DatabaseModel Build(string sql, string? filePath = null)
        => new SemanticPipeline().Execute([new PgQueryParser().Parse(sql) with { FilePath = filePath }]);
}

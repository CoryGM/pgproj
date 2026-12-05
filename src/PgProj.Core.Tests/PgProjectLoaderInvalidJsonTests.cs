namespace PgProj.Core.Tests;

/// <summary>
/// G-381: an error in <c>pgproj.json</c> gave the JSON reader's own position, a line counted from 0 and a column in bytes (<c>LineNumber: 2 |
/// BytePositionInLine: 2</c>). It now gives the line counted from 1 and the column in characters, as every other position pgproj reports.
/// </summary>
[TestClass]
public sealed class PgProjectLoaderInvalidJsonTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "pgproj-g381");

    private static string ProjectFile => Path.Combine(Root, "pgproj.json");

    [TestMethod]
    public void ABadTokenIsReportedAtItsLineAndColumnCountedFromOne()
    {
        var message = LoadError("{\n  \"name\": \"p\",\n  x\n}\n");

        Assert.AreEqual($"Project file '{ProjectFile}' contains invalid JSON at line 3, column 3: 'x' is an invalid start of a property name. Expected a '\"'.", message);
    }

    [TestMethod]
    public void TheColumnCountsCharactersNotBytes()
    {
        // é is two bytes in UTF-8 and 😀 four (two UTF-16 units), yet each is one character; the error is at the comma after the value.
        var message = LoadError("{ \"name\": \"é😀\" \"version\": \"1\" }");

        StringAssert.StartsWith(message, $"Project file '{ProjectFile}' contains invalid JSON at line 1, column 16: ");
    }

    [TestMethod]
    public void AValueOfTheWrongKindIsNamedByItsSetting()
    {
        var message = LoadError("{\n  \"name\": \"p\",\n  \"version\": \"1\",\n  \"source\": \"./Schema\",\n  \"excludeGrants\": \"yes\"\n}\n");

        // The reader stops just past the value.
        Assert.AreEqual($"Project file '{ProjectFile}' contains invalid JSON at line 5, column 25: the value of 'excludeGrants' is not true or false.", message);
    }

    [TestMethod]
    public void AnUnclosedObjectIsReportedWithoutTheReadersWording()
    {
        var message = LoadError("{\n  \"name\": \"p\"\n");

        Assert.AreEqual($"Project file '{ProjectFile}' contains invalid JSON at line 3, column 1: the file ends before every object and list in it is closed.", message);
    }

    [TestMethod]
    public void AListOfTheWrongKindIsNamedToo()
    {
        var message = LoadError("{ \"name\": \"p\", \"version\": \"1\", \"source\": \"./Schema\", \"schemas\": \"app\" }");

        StringAssert.EndsWith(message, ": the value of 'schemas' is not a list.");
    }

    private static string LoadError(string json)
    {
        var source = new InMemoryFileSource().Set(ProjectFile, json);
        return Assert.ThrowsExactly<PgProjectValidationException>(() => new PgProjectLoader().Load(source, ProjectFile)).Message;
    }
}

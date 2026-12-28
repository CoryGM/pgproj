using System.Collections;
using System.Diagnostics;

namespace Hkmast.Cli.Tests;

/// <summary>The names from before the rename of 0.6.0 (pgproj) are read until 1.0 where the new one is absent, with a warning; the new one always wins.</summary>
[TestClass]
public sealed class FormerNamesTests
{
    private const string Project = """{"name":"p","version":"1","source":"./sql"}""";

    [TestMethod]
    public void AFolderWithOnlyTheFormerProjectFileIsBuiltWithAWarning()
    {
        using var folder = new Folder();
        folder.Write("pgproj.json", Project);

        var run = folder.Run([], "build");

        Assert.AreEqual(0, run.ExitCode, run.Error);
        StringAssert.Contains(run.Out, "Loaded project: p");
        StringAssert.Contains(run.Error, "pgproj.json is now called hkmast.json");
    }

    [TestMethod]
    public void TheNewProjectFileWinsAndNothingIsSaid()
    {
        using var folder = new Folder();
        folder.Write("pgproj.json", Project);
        folder.Write("hkmast.json", Project.Replace("\"p\"", "\"new\"", StringComparison.Ordinal));

        var run = folder.Run([], "build");

        StringAssert.Contains(run.Out, "Loaded project: new");
        Assert.AreEqual(string.Empty, run.Error);
    }

    [TestMethod]
    public void AFormerProjectFileNamedWithProjectIsReadWithoutAWarning()
    {
        using var folder = new Folder();
        folder.Write("pgproj.json", Project);

        var run = folder.Run([], "build", "--project", "pgproj.json");

        Assert.AreEqual(0, run.ExitCode, run.Error);
        Assert.AreEqual(string.Empty, run.Error, "a file named on the command line may be called anything");
    }

    [TestMethod]
    public void JsonOutputStaysADocumentAndQuietHidesTheWarning()
    {
        using var folder = new Folder();
        folder.Write("pgproj.json", Project);

        var json = folder.Run([], "build", "--format", "json");
        using var document = System.Text.Json.JsonDocument.Parse(json.Out);
        StringAssert.Contains(json.Error, "is now called hkmast.json");

        Assert.AreEqual(string.Empty, folder.Run([], "build", "--quiet").Error);
    }

    [TestMethod]
    public void AFolderWithNeitherIsToldTheNewName()
    {
        using var folder = new Folder();

        var run = folder.Run([], "build");

        Assert.AreEqual(1, run.ExitCode);
        StringAssert.Contains(run.Error, "hkmast.json");
        Assert.IsFalse(run.Error.Contains("pgproj", StringComparison.OrdinalIgnoreCase), run.Error);
    }

    [TestMethod]
    public void InitDoesNotWriteANewProjectFileBesideAFormerOne()
    {
        using var folder = new Folder();
        folder.Write("pgproj.json", Project);

        var run = folder.Run([], "init", "--source-connection", "Host=127.0.0.1;Port=1;Database=none;Timeout=1", "--output", "new");

        Assert.AreEqual(1, run.ExitCode);
        StringAssert.Contains(run.Error, "is already a project here");
        Assert.IsFalse(File.Exists(Path.Combine(folder.Path, "hkmast.json")));
    }

    [TestMethod]
    public void AFormerVariableIsReadWithAWarningThatDoesNotShowItsValue()
    {
        using var folder = new Folder();
        folder.Write("hkmast.json", Project);

        var run = folder.Run([("PGPROJ_TARGET_CONNECTION", "Host=127.0.0.1;Port=1;Database=former_one;Timeout=1;Password=s3cret")], "about");

        StringAssert.Contains(run.Error, "PGPROJ_TARGET_CONNECTION is now called HKMAST_TARGET_CONNECTION");
        StringAssert.Contains(run.Out, "the PGPROJ_TARGET_CONNECTION environment variable");
        StringAssert.Contains(run.Out, "former_one");
        Assert.IsFalse((run.Out + run.Error).Contains("s3cret", StringComparison.Ordinal));
    }

    [TestMethod]
    public void TheNewVariableWins()
    {
        string? Both(string name) => name switch { "HKMAST_TARGET_CONNECTION" => "new", "PGPROJ_TARGET_CONNECTION" => "former", "PGPROJ_SOURCE_CONNECTION" => "source", _ => null };

        Assert.AreEqual("new", ConnectionSettings.ResolveTarget(null, "project", Both));
        Assert.AreEqual("source", ConnectionSettings.ResolveSource(null, "project", Both));
        Assert.AreEqual("source", ConnectionSettings.ResolveInitSource(null, Both));
    }

    [TestMethod]
    public void ScriptVariablesAreReadByBothPrefixesAndOnlyTheOnesInUseAreWarnedAbout()
    {
        var environment = new Hashtable
        {
            ["PGPROJ_VAR_region"] = "former",
            ["PGPROJ_VAR_owner"] = "former",
            ["HKMAST_VAR_region"] = "new",
            ["PGPROJ_SOURCE_CONNECTION"] = "Host=a",
            ["PGPROJ_TARGET_CONNECTION"] = "Host=b",
            ["HKMAST_TARGET_CONNECTION"] = "Host=c",
        };

        var variables = ScriptVariableSettings.Read(environment);

        Assert.AreEqual("new", variables["region"]);
        Assert.AreEqual("former", variables["owner"]);
        CollectionAssert.AreEqual(
            new[] { ("PGPROJ_SOURCE_CONNECTION", "HKMAST_SOURCE_CONNECTION"), ("PGPROJ_VAR_owner", "HKMAST_VAR_owner") },
            FormerNames.FormerVariablesSet(environment).ToArray());
    }

    [TestMethod]
    public void AFileGeneratedUnderTheFormerNameIsStillTheToolsOwn()
    {
        using var folder = new Folder();
        folder.Write("former.md", "<!-- Generated by pgproj --erd -->\n# Entity relationship diagram\n");
        folder.Write("mine.md", "# Notes about pgproj\n");

        Assert.IsTrue(FilePlacement.IsGenerated(Path.Combine(folder.Path, "former.md")));
        Assert.IsFalse(FilePlacement.IsGenerated(Path.Combine(folder.Path, "mine.md")));
    }

    /// <summary>A project folder the real program is run in, so the default project file and the environment are the process's own.</summary>
    private sealed class Folder : IDisposable
    {
        public Folder() => Directory.CreateDirectory(System.IO.Path.Combine(Path, "sql"));

        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hkmast-former-" + Guid.NewGuid().ToString("N"));

        public void Write(string name, string text) => File.WriteAllText(System.IO.Path.Combine(Path, name), text);

        public (int ExitCode, string Out, string Error) Run((string Name, string Value)[] variables, params string[] args)
        {
            var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path ? path : "dotnet";
            var startInfo = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = Path };
            foreach (var name in startInfo.Environment.Keys.Where(static key => key.StartsWith("PGPROJ_", StringComparison.OrdinalIgnoreCase) || key.StartsWith("HKMAST_", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                startInfo.Environment.Remove(name);
            }

            foreach (var (name, value) in variables)
            {
                startInfo.Environment[name] = value;
            }

            startInfo.ArgumentList.Add(System.IO.Path.Combine(AppContext.BaseDirectory, "hkmast.dll"));
            foreach (var argument in args)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo)!;
            var error = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return (process.ExitCode, output, error.Result);
        }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}

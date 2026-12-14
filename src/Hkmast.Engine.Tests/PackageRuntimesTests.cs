using System.Text.RegularExpressions;

namespace Hkmast.Engine.Tests;

/// <summary>
/// G-319: the Hkmast.Engine package runs on the runtimes libpg_query is built for, and says so in four places that must agree: the libraries the parser
/// copies (Hkmast.Parser.csproj), the libraries the package carries (Hkmast.Engine.csproj), the runtimes its build check accepts
/// (buildTransitive/Hkmast.Engine.targets), and the platforms its readme names. Adding a runtime to one and not the others fails here.
/// </summary>
[TestClass]
public sealed partial class PackageRuntimesTests
{
    private static readonly string[] Expected = ["linux-arm64", "linux-x64", "osx-arm64", "win-arm64", "win-x64"];

    [TestMethod]
    public void ThePackageCarriesAndAcceptsTheRuntimesTheParserIsBuiltFor()
    {
        var root = RepositoryRoot();
        var parser = File.ReadAllText(Path.Combine(root, "src", "Hkmast.Parser", "Hkmast.Parser.csproj"));
        var engine = File.ReadAllText(Path.Combine(root, "src", "Hkmast.Engine", "Hkmast.Engine.csproj"));
        var check = File.ReadAllText(Path.Combine(root, "src", "Hkmast.Engine", "buildTransitive", "Hkmast.Engine.targets"));
        var readme = File.ReadAllText(Path.Combine(root, "src", "Hkmast.Engine", "README.md"));

        CollectionAssert.AreEqual(Expected, Runtimes(LinkedRuntime().Matches(parser)), "the parser's libraries");
        CollectionAssert.AreEqual(Expected, Runtimes(PackedRuntime().Matches(engine)), "the package's libraries");
        CollectionAssert.AreEqual(Expected, Runtimes(AcceptedRuntimes().Match(check).Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries)), "the build check");
        foreach (var runtime in Expected)
        {
            StringAssert.Contains(readme, runtime, "the readme names the platforms");
        }
    }

    private static string[] Runtimes(MatchCollection matches) => Runtimes(matches.Select(static match => match.Groups[1].Value));

    private static string[] Runtimes(IEnumerable<string> runtimes) => [.. runtimes.Distinct().Order(StringComparer.Ordinal)];

    [GeneratedRegex(@"Link=""runtimes/([a-z0-9-]+)/native/")]
    private static partial Regex LinkedRuntime();

    [GeneratedRegex(@"PackagePath=""runtimes/([a-z0-9-]+)/native/")]
    private static partial Regex PackedRuntime();

    [GeneratedRegex(@"<_HkmastEngineRuntimes>([^<]*)</_HkmastEngineRuntimes>")]
    private static partial Regex AcceptedRuntimes();

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "hkmast.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The repository root (hkmast.slnx) was not found above " + AppContext.BaseDirectory);
    }
}

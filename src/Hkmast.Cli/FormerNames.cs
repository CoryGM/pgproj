using System.Collections;
using System.CommandLine;

namespace Hkmast.Cli;

/// <summary>
/// The names of this tool's settings from before it was renamed in 0.6.0, when it was pgproj. Until 1.0 each is still read where its new name is absent, with
/// a warning: the project file <c>pgproj.json</c>, and the environment variables that start with <c>PGPROJ_</c>. The new name always wins.
/// </summary>
internal static class FormerNames
{
    internal const string ProjectFile = "hkmast.json";

    internal const string FormerProjectFile = "pgproj.json";

    private const string VariablePrefix = "HKMAST_";

    private const string FormerVariablePrefix = "PGPROJ_";

    /// <summary>The project file a command reads when <c>--project</c> is not given: <c>hkmast.json</c>, or <c>pgproj.json</c> when only that is there.</summary>
    internal static string DefaultProjectFile()
        => !File.Exists(ProjectFile) && File.Exists(FormerProjectFile) ? FormerProjectFile : ProjectFile;

    /// <summary>What <paramref name="variable"/> was called: <c>PGPROJ_TARGET_CONNECTION</c> for <c>HKMAST_TARGET_CONNECTION</c>.</summary>
    internal static string FormerVariable(string variable) => FormerVariablePrefix + variable[VariablePrefix.Length..];

    /// <summary>The value of <paramref name="variable"/>, or of its former name when it is not set, and the name it came from; null when neither is set.</summary>
    internal static (string Value, string Name)? ReadVariable(string variable, Func<string, string?> environment)
    {
        foreach (var name in new[] { variable, FormerVariable(variable) })
        {
            if (environment(name) is { } value && !string.IsNullOrWhiteSpace(value))
            {
                return (value, name);
            }
        }

        return null;
    }

    /// <summary>Warns about each former name this run meets. Every command's log is made through here, so none of them has to remember to.</summary>
    internal static void Warn(ParseResult parseResult, CliLog log)
    {
        if (parseResult.GetResult("--project") is System.CommandLine.Parsing.OptionResult { Implicit: true } project
            && string.Equals(project.GetValueOrDefault<string>(), FormerProjectFile, StringComparison.Ordinal))
        {
            log.Warning($"Warning: {FormerProjectFile} is now called {ProjectFile}. The old name is read until 1.0: rename the file.");
        }

        foreach (var (former, current) in FormerVariablesSet(Environment.GetEnvironmentVariables()))
        {
            log.Warning($"Warning: the environment variable {former} is now called {current}. The old name is read until 1.0: rename it.");
        }
    }

    /// <summary>The variables <paramref name="environment"/> sets by their former name only, each with its new name, in order.</summary>
    internal static IReadOnlyList<(string Former, string Current)> FormerVariablesSet(IDictionary environment)
    {
        var renamed = new List<(string, string)>();
        foreach (var variable in new[] { ConnectionSettings.SourceVariable, ConnectionSettings.TargetVariable })
        {
            if (ReadVariable(variable, name => environment[name] as string) is { } read && read.Name != variable)
            {
                renamed.Add((read.Name, variable));
            }
        }

        var former = ScriptVariableSettings.ReadPrefixed(environment, ScriptVariableSettings.FormerPrefix);
        var current = ScriptVariableSettings.ReadPrefixed(environment, ScriptVariableSettings.Prefix);
        renamed.AddRange(former.Keys
            .Where(name => !current.ContainsKey(name))
            .Order(StringComparer.Ordinal)
            .Select(static name => (ScriptVariableSettings.FormerPrefix + name, ScriptVariableSettings.Prefix + name)));
        return renamed;
    }
}

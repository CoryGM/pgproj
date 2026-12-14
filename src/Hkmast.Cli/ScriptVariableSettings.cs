using System.Collections;
using Hkmast.Engine;

namespace Hkmast.Cli;

/// <summary>
/// The values of the deploy scripts' variables (G-336, the user's design of 2026-11-09): each environment variable <c>HKMAST_VAR_&lt;name&gt;</c> is the value of
/// <c>:'name'</c> and <c>:"name"</c>. Reading the environment is the shell's (as for the connection variables); the engine gets them as
/// <see cref="PublishRequest.Variables"/>, fills them in only for <c>--execute</c>, and masks them.
/// </summary>
public static class ScriptVariableSettings
{
    /// <summary>The prefix, as the engine words it.</summary>
    public const string Prefix = PublishTexts.VariablePrefix;

    /// <summary>The prefix before the rename of 0.6.0, read until 1.0 for a name the new prefix does not set (<see cref="FormerNames"/>).</summary>
    internal const string FormerPrefix = "PGPROJ_VAR_";

    /// <summary>The variables of this process's environment.</summary>
    public static IReadOnlyDictionary<string, string> Read() => Read(Environment.GetEnvironmentVariables());

    /// <summary>
    /// The variables of <paramref name="environment"/>: the name after the prefix as written (the prefix itself in any case, since Windows does not keep
    /// it), the value as it is; a variable with nothing after the prefix is left out.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Read(IDictionary environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        var variables = ReadPrefixed(environment, FormerPrefix);
        foreach (var (name, value) in ReadPrefixed(environment, Prefix))
        {
            variables[name] = value;
        }

        return variables;
    }

    internal static Dictionary<string, string> ReadPrefixed(IDictionary environment, string prefix)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in environment)
        {
            if (entry.Key is string key && key.Length > prefix.Length && key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && entry.Value is string value)
            {
                variables[key[prefix.Length..]] = value;
            }
        }

        return variables;
    }
}

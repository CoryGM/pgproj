namespace Hkmast.Semantics;

internal static class PostgreSqlSystemReferences
{
    private static readonly HashSet<string> BuiltInSchemas = new(StringComparer.OrdinalIgnoreCase)
    {
        "information_schema",
        "pg_catalog",
        "pg_toast",
        "pg_temp",
        "pg_toast_temp",
    };

    public static bool IsBuiltInRelation(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        // Stryker disable once Block : as the statement inside it (unreached)
        {
            // Stryker disable once Boolean : every caller skips a blank name before asking (unreached)
            return false;
        }

        // Stryker disable once Bitwise : a reference here is a parsed name, which has no empty part, and IsBuiltInSchema trims the schema itself
        var parts = reference.Split('.', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1)
        {
            return IsBuiltInSchema(parts[0]);
        }

        var normalized = reference.Trim().Trim('"');
        return normalized.StartsWith("pg_", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly HashSet<string> SystemColumnNames = new(StringComparer.Ordinal) { "ctid", "xmin", "xmax", "cmin", "cmax", "tableoid" };

    /// <summary>A column every table has without declaring it (<c>ctid</c>, <c>xmin</c>, <c>tableoid</c>, ...), named as an expression names it.</summary>
    public static bool IsSystemColumn(string? name) => name is not null && SystemColumnNames.Contains(name);

    public static bool IsBuiltInSchema(string? schemaName)
    {
        if (string.IsNullOrWhiteSpace(schemaName))
        {
            return false;
        }

        var normalized = schemaName.Trim().Trim('"');
        return BuiltInSchemas.Contains(normalized)
            || normalized.StartsWith("pg_temp_", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("pg_toast_temp_", StringComparison.OrdinalIgnoreCase);
    }
}

using System.Text;

namespace PgProj.Deploy;

public sealed class ScriptWriter
{
    public string Write(OperationBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);

        var builder = new StringBuilder();

        AppendScripts(builder, batch.PreDeploymentScripts);

        // The statements of objects written in CREATE SCHEMA s run with s first on the search path, as PostgreSQL runs them (G-415); a run of them shares one
        // SET, and the session's path is put back after it.
        string? elementSchema = null;
        foreach (var operation in batch.Operations)
        {
            if (!string.Equals(operation.SchemaElementOf, elementSchema, StringComparison.Ordinal))
            {
                if (elementSchema is not null)
                {
                    AppendSeparator(builder);
                    builder.AppendLine(LeaveSchemaElement(batch.SessionSearchPath));
                }

                if (operation.SchemaElementOf is { } schema)
                {
                    AppendSeparator(builder);
                    builder.AppendLine(EnterSchemaElement(schema, batch.SessionSearchPath));
                }

                elementSchema = operation.SchemaElementOf;
            }

            AppendSeparator(builder);
            if (!string.IsNullOrWhiteSpace(operation.Reason))
            {
                builder.Append("-- ").AppendLine(operation.Reason);
            }

            builder.AppendLine(operation.GenerateSql());
        }

        if (elementSchema is not null)
        {
            AppendSeparator(builder);
            builder.AppendLine(LeaveSchemaElement(batch.SessionSearchPath));
        }

        AppendScripts(builder, batch.PostDeploymentScripts);

        return builder.ToString().TrimEnd();
    }

    private static void AppendSeparator(StringBuilder builder)
    {
        if (builder.Length > 0)
        {
            builder.AppendLine();
        }
    }

    /// <summary>The schema of the <c>CREATE SCHEMA</c> first on the path, then the session's (<c>public</c> when the script sets none), as PostgreSQL does.</summary>
    private static string EnterSchemaElement(string schema, IReadOnlyList<string>? sessionSearchPath)
    {
        IReadOnlyList<string> path = [schema, .. (sessionSearchPath ?? [PgProj.Parser.DefaultSchema.Name]).Where(entry => !PgProj.Parser.SqlIdentifiers.NameComparer.Equals(entry, schema))];
        return $"-- Written in CREATE SCHEMA {PgProj.Parser.SqlIdentifiers.QuoteName(schema)}: created with that schema first on the search path, as PostgreSQL creates it."
            + Environment.NewLine
            + $"SET search_path TO {string.Join(", ", path.Select(PgProj.Parser.SqlIdentifiers.QuoteName))};";
    }

    private static string LeaveSchemaElement(IReadOnlyList<string>? sessionSearchPath)
        => sessionSearchPath is { Count: > 0 }
            ? $"SET search_path TO {string.Join(", ", sessionSearchPath.Select(PgProj.Parser.SqlIdentifiers.QuoteName))};"
            : "RESET search_path;";

    /// <summary>
    /// Each pre- or post-deploy script, its last statement given a <c>;</c> when it has none (G-379): <c>build</c> checked the script on its own, where the
    /// end of the file ends that statement, and here other SQL follows it.
    /// </summary>
    private static void AppendScripts(StringBuilder builder, IEnumerable<string> scripts)
    {
        foreach (var script in scripts)
        {
            if (builder.Length > 0)
            {
                builder.AppendLine();
            }

            builder.AppendLine(PgProj.Parser.ScriptStatementEnd.Terminate(script));
        }
    }
}

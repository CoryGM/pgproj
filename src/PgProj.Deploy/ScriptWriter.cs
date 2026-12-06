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
                    builder.AppendLine(SchemaElementSession.LeaveStatement(batch.SessionSearchPath));
                }

                if (operation.SchemaElementOf is { } schema)
                {
                    AppendSeparator(builder);
                    builder.AppendLine(SchemaElementSession.EnterScript(schema, batch.SessionSearchPath));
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
            builder.AppendLine(SchemaElementSession.LeaveStatement(batch.SessionSearchPath));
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

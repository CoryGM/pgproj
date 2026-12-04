using System.Text;

namespace PgProj.Deploy;

public sealed class ScriptWriter
{
    public string Write(OperationBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);

        var builder = new StringBuilder();

        AppendScripts(builder, batch.PreDeploymentScripts);

        foreach (var operation in batch.Operations)
        {
            if (builder.Length > 0)
            {
                builder.AppendLine();
            }

            if (!string.IsNullOrWhiteSpace(operation.Reason))
            {
                builder.Append("-- ").AppendLine(operation.Reason);
            }

            builder.AppendLine(operation.GenerateSql());
        }

        AppendScripts(builder, batch.PostDeploymentScripts);

        return builder.ToString().TrimEnd();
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

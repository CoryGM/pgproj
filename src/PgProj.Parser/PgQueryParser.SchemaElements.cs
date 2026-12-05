using System.Text.Json;

namespace PgProj.Parser;

public sealed partial class PgQueryParser
{
    /// <summary>
    /// The elements of <c>CREATE SCHEMA s CREATE TABLE ... CREATE VIEW ... CREATE INDEX ... CREATE SEQUENCE ... CREATE TRIGGER ... GRANT ...</c> (G-360).
    /// Each is read as a statement of its own: from its own text (the readers that scan a statement's text from its start, a column's DEFAULT, an index's
    /// key and predicate, a view's body, a trigger's <c>WHEN</c>, see only the element), with the positions of the parse tree still counted from the start
    /// of the file, and in the schema being created, where PostgreSQL creates it.
    /// </summary>
    private static void VisitSchemaElements(JsonElement createSchema, ICollection<SqlNode> nodes, string statementSql, int statementOffset)
    {
        if (!TryGetDirectProperty(createSchema, "schemaElts", out var elementList)
            || elementList.ValueKind != JsonValueKind.Array
            || elementList.GetArrayLength() == 0)
        {
            return;
        }

        var elements = elementList.EnumerateArray().ToArray();
        var schemaName = OwnerStatementReader.ReadCreateSchemaName(createSchema)?.Name;
        var spans = FindSchemaElementSpans(statementSql, statementOffset, elements);
        if (spans is null && s_context is { } unsplit)
        {
            // Never expected: the elements are read from the whole statement, as before, and the build says so.
            unsplit.Diagnostics.Add(StatementDiagnostic(
                SqlDiagnosticSeverity.Warning,
                "pgproj could not find where each element of this CREATE SCHEMA starts, so each was read from the text of the whole statement and may have taken another element's DEFAULT, index key, view body or trigger WHEN; write the elements as statements of their own.",
                statementOffset,
                statementSql.Length));
        }

        if (schemaName is null && s_context is { } unnamed)
        {
            unnamed.Diagnostics.Add(StatementDiagnostic(
                SqlDiagnosticSeverity.Warning,
                "The schema of CREATE SCHEMA AUTHORIZATION CURRENT_USER (or SESSION_USER) is named after whoever runs the script, so its elements were put in the default schema; name the schema.",
                statementOffset,
                statementSql.Length));
        }

        for (var index = 0; index < elements.Length; index++)
        {
            // From the element's first token to its last: a comment after it, before the next element, is not part of it (a trigger and a view's
            // query are deployed as written, with a semicolon after them, which a trailing -- comment would swallow).
            var (start, end) = spans?[index] ?? (0, statementSql.Length);
            var elementSql = spans is null ? statementSql : statementSql[start..end];
            var elementOffset = statementOffset + start;
            var firstNode = nodes.Count;

            var context = s_context;
            var (previousSql, previousOffset) = context is null ? (statementSql, statementOffset) : (context.StatementSql, context.StatementOffset);
            if (context is not null)
            {
                context.StatementSql = elementSql;
                context.StatementOffset = elementOffset;
            }

            try
            {
                VisitElement(elements[index], nodes, currentTableName: null, currentSchemaName: null, currentColumnName: null, elementSql, elementOffset);
            }
            finally
            {
                if (context is not null)
                {
                    context.StatementSql = previousSql;
                    context.StatementOffset = previousOffset;
                }
            }

            if (nodes is List<SqlNode> list)
            {
                PlaceSchemaElement(elements[index], list, firstNode, schemaName, elementSql, elementOffset);
            }
        }
    }

    /// <summary>
    /// Puts the nodes an element made in the schema being created (when it is known), qualifies the table in a trigger's statement, which is deployed as
    /// written, and gives a node without a place of its own the element's place.
    /// </summary>
    private static void PlaceSchemaElement(JsonElement element, List<SqlNode> nodes, int firstNode, string? schemaName, string elementSql, int elementOffset)
    {
        var range = s_context is { } context ? UnmodeledStatementReader.SourceRangeOf(context.Sql, elementOffset, elementSql.Length) : null;
        for (var index = firstNode; index < nodes.Count; index++)
        {
            var node = nodes[index];
            if (schemaName is not null)
            {
                if (IsSchemaElementDeclaration(node)
                    && node.SchemaName is { Length: > 0 } written
                    && !string.Equals(written, schemaName, StringComparison.Ordinal)
                    && s_context is { } errorContext)
                {
                    // PostgreSQL refuses the statement with this message.
                    errorContext.Diagnostics.Add(StatementDiagnostic(
                        SqlDiagnosticSeverity.Error,
                        $"CREATE specifies a schema ({written}) different from the one being created ({schemaName}).",
                        elementOffset,
                        elementSql.Length));
                }

                if (node is TriggerNode trigger && string.IsNullOrWhiteSpace(trigger.SchemaName))
                {
                    node = trigger with { RawStatement = QualifyTriggerTable(element, trigger.RawStatement, schemaName, elementOffset) };
                }

                node = DefaultSchema.ApplyToSchemaElement(node, schemaName);

                // PostgreSQL creates the element with the schema first on the search path (G-415): the names it writes are resolved there first.
                node = node is TableNode table
                    ? table with { SchemaElementOf = schemaName, Columns = table.Columns.Select(column => column with { SchemaElementOf = schemaName }).ToArray() }
                    : node with { SchemaElementOf = schemaName };
            }

            if (node.Range is null && range is not null)
            {
                node = node with { Range = range };
            }

            nodes[index] = node;
        }
    }

    /// <summary>The nodes whose own name PostgreSQL puts in the schema being created: a table and its parts, a view, a sequence, an index's or trigger's table.</summary>
    private static bool IsSchemaElementDeclaration(SqlNode node)
        => node is TableNode or ViewNode or SequenceNode or IndexNode or TriggerNode;

    /// <summary>
    /// A trigger is deployed as written (<see cref="TriggerNode.RawStatement"/>), and an element's <c>ON a</c> means the table in the schema being created,
    /// which a script run on the project's search path would not find: the schema is written before the table's name, where the parse tree places it.
    /// </summary>
    private static string? QualifyTriggerTable(JsonElement element, string? rawStatement, string schemaName, int elementOffset)
    {
        if (rawStatement is null
            || !TryGetDirectProperty(element, "CreateTrigStmt", out var trigger)
            || !TryGetDirectProperty(trigger, "relation", out var relation)
            || !TryGetDirectInt32Property(relation, "location", out var location)
            || location - elementOffset is not (>= 0 and var at)
            || at >= rawStatement.Length)
        {
            return rawStatement;
        }

        return string.Concat(rawStatement.AsSpan(0, at), SqlIdentifiers.QuoteName(schemaName), ".", rawStatement.AsSpan(at));
    }

    /// <summary>
    /// Where each element is in <paramref name="statementSql"/>, from its first token to the end of its last. An element starts at each <c>CREATE</c> or
    /// <c>GRANT</c> that is a token of the statement outside parentheses after its first (PostgreSQL's lexer gives the tokens, so a word in a string, a
    /// quoted name, or a comment is not one; both words are reserved, so neither can be a name; <c>WITH GRANT OPTION</c> is not an element). Null when
    /// those are not one for each element, in order, each holding the positions its parse tree gives.
    /// </summary>
    private static List<(int Start, int End)>? FindSchemaElementSpans(string statementSql, int statementOffset, IReadOnlyList<JsonElement> elements)
    {
        // The lexer gives comments as tokens too; an element is only its words and symbols.
        if (SourceText.Scan(statementSql) is not { } scanned
            || scanned.Where(token => !IsCommentToken(statementSql, token)).ToList() is not { Count: > 0 } tokens)
        {
            return null;
        }

        var starts = new List<int>();
        var lastTokenEnds = new List<int>();
        var depth = 0;
        for (var index = 1; index < tokens.Count; index++)
        {
            var (start, end) = tokens[index];
            var text = statementSql.AsSpan(start, end - start);
            if (text is "(" or "[")
            {
                depth++;
            }
            else if (text is ")" or "]")
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (depth == 0
                && (text.Equals("create", StringComparison.OrdinalIgnoreCase)
                    || (text.Equals("grant", StringComparison.OrdinalIgnoreCase)
                        && !statementSql.AsSpan(tokens[index - 1].Start, tokens[index - 1].End - tokens[index - 1].Start).Equals("with", StringComparison.OrdinalIgnoreCase))))
            {
                if (starts.Count > 0)
                {
                    lastTokenEnds.Add(tokens[index - 1].End);
                }

                starts.Add(start);
            }
        }

        if (starts.Count != elements.Count)
        {
            return null;
        }

        // The last element ends with the statement's last token that is not its semicolon.
        var last = tokens.Count - 1;
        while (last > 0 && tokens[last].End - tokens[last].Start == 1 && statementSql[tokens[last].Start] == ';')
        {
            last--;
        }

        lastTokenEnds.Add(tokens[last].End);

        for (var index = 0; index < elements.Count; index++)
        {
            var isGrant = TryGetDirectProperty(elements[index], "GrantStmt", out _);
            var word = statementSql.AsSpan(starts[index], isGrant ? 5 : 6);
            if (!word.Equals(isGrant ? "grant" : "create", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            var end = lastTokenEnds[index];
            var positions = new List<int>();
            CollectPositions(elements[index], positions);
            if (end <= starts[index] || positions.Any(position => position - statementOffset < starts[index] || position - statementOffset >= end))
            {
                return null;
            }
        }

        return starts.Select((start, index) => (start, lastTokenEnds[index])).ToList();
    }

    private static bool IsCommentToken(string sql, (int Start, int End) token)
        => token.End - token.Start >= 2 && (sql.AsSpan(token.Start, 2) is "--" or "/*");

    /// <summary>Every <c>location</c> the parse tree gives inside <paramref name="element"/>.</summary>
    private static void CollectPositions(JsonElement element, List<int> positions)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("location") && property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetInt32(out var location) && location >= 0)
                    {
                        positions.Add(location);
                    }
                    else
                    {
                        CollectPositions(property.Value, positions);
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var child in element.EnumerateArray())
                {
                    CollectPositions(child, positions);
                }

                break;
        }
    }

    /// <summary>A diagnostic placed on the text from <paramref name="offset"/> (an index in the file) for <paramref name="length"/> characters.</summary>
    private static SqlDiagnostic StatementDiagnostic(SqlDiagnosticSeverity severity, string message, int offset, int length)
    {
        var sql = s_context!.Sql;
        var range = UnmodeledStatementReader.SourceRangeOf(sql, offset, length);
        return new SqlDiagnostic(severity, message, nameof(PgQueryParser), range.Line)
        {
            Column = range.Column,
            EndLine = range.EndLine,
            EndColumn = range.EndColumn,
        };
    }
}

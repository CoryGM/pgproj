// Step 11 — ExpressionNormalizationPass
// Implement the ExpressionNormalizationPass for the semantic pipeline.
// This pass performs *expression normalization* — rewriting ExpressionNode trees
// into canonical, comparable forms. It runs AFTER SemanticBinder (Deep Binding)
// and BEFORE FunctionBodySemanticPass.
//
// === Goals ===
// 1. Normalize ExpressionNode trees into canonical form:
//      - normalize identifier casing (lowercase for PostgreSQL)
//      - normalize table-qualified and schema-qualified identifiers
//      - normalize operator shapes (flatten nested binary ops)
//      - normalize function call shapes (lowercase names, canonical argument order)
//      - normalize literal representations (trim quotes, unify numeric formats)
//      - normalize composite expressions (flatten nested lists)
// 2. Prepare expressions for:
//      - semantic binding (Step 12)
//      - diffing (Step 14)
//      - CHECK expression validation (Step 12)
//      - function body semantic mapping (Step 12)
// 3. Do NOT:
//      - resolve types (TypeResolutionPass)
//      - bind semantic references (SemanticBinder)
//      - extract dependencies (DeepDependencyPass)
//      - validate expressions (ValidationPass)
// 4. ExpressionNormalizationPass must remain syntactic-only.
//
// === Requirements ===
// - Create an ExpressionNormalizationPass class with:
//       DatabaseModel Execute(DatabaseModel model)
// - For each semantic definition:
//       - Normalize ExpressionNode trees:
//             * ColumnDefinition.DefaultExpressionNode
//             * ConstraintDefinition.CheckExpressionNode
//             * ViewDefinition.SelectExpressionNode
//             * IndexDefinition.PredicateExpressionNode
//             * FunctionDefinition.BodyExpressionNode
// - Add helper methods:
//       - NormalizeExpression(ExpressionNode node) → ExpressionNode
//       - NormalizeIdentifier(ExpressionNode node)
//       - NormalizeFunctionCall(ExpressionNode node)
//       - NormalizeOperator(ExpressionNode node)
//       - NormalizeLiteral(ExpressionNode node)
//       - NormalizeComposite(ExpressionNode node)
//       - AddDiagnostic(List<SemanticDiagnostic> diagnostics, string message, string source)
//
// === Normalization Rules ===
// - Identifiers:
//       * lowercase all identifiers (PostgreSQL canonical form)
//       * convert "schema.table.column" → ["schema", "table", "column"] components
//       * trim whitespace
// - Function calls:
//       * lowercase function names
//       * normalize argument lists (remove empty args, flatten nested lists)
// - Operators:
//       * flatten nested binary operators (e.g., ((a + b) + c) → a + b + c)
//       * normalize operator names (e.g., "AND", "and" → "and")
// - Literals:
//       * trim quotes for strings
//       * normalize numeric formats (e.g., "01" → "1")
//       * normalize boolean literals ("TRUE" → "true")
// - Composite expressions:
//       * flatten nested composite nodes
//       * remove empty children
//
// === Diagnostics ===
// - Emit warnings for:
//       * malformed ExpressionNode trees
//       * unknown expression kinds
//       * normalization failures
//
// === TODO for deeper semantic handling (later passes) ===
// - CHECK expression semantic binding (Step 12)
// - Function body semantic mapping (Step 12)
// - View expression semantic mapping (Step 13)
// - DiffEngine semantic comparison (Step 14)
//
// === Copilot Guidance ===
// Generate scaffolding and initial implementations.
// Focus on syntactic normalization only.
// Emit diagnostics for malformed expressions.
// Leave TODO comments for deeper semantic handling.
// Begin by generating ExpressionNormalizationPass.cs with an Execute() method and stubs for
// NormalizeExpression(), NormalizeIdentifier(), NormalizeFunctionCall(),
// NormalizeOperator(), NormalizeLiteral(), NormalizeComposite(), and AddDiagnostic().

using System.Globalization;

namespace Hkmast.Semantics;

internal sealed class ExpressionNormalizationPass
{
    internal static string NormalizeExpression(string expr)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expr);

        return CollapseWhiteSpace(expr);
    }

    /// <summary>
    /// The text with each run of white space made one space, and none at either end, outside quoted text: a string constant (<c>'A  B'</c>, with <c>E'...'</c>'s
    /// backslash escapes), a quoted identifier, and a dollar-quoted string keep theirs, as PostgreSQL keeps them (G-480: <c>'A  B'</c> and <c>'A B'</c> compared
    /// the same).
    /// </summary>
    internal static string CollapseWhiteSpace(string text)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        var pendingSpace = false;
        var index = 0;
        while (index < text.Length)
        {
            var character = text[index];
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                index++;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            var end = QuotedEnd(text, index);
            builder.Append(text, index, end - index);
            index = end;
        }

        return builder.ToString();
    }

    /// <summary>Where the token starting at <paramref name="start"/> ends: past the closing quote of quoted text, else just past its first character.</summary>
    private static int QuotedEnd(string text, int start)
    {
        var character = text[start];
        if (character is '\'' or '"')
        {
            var escapes = character == '\'' && start > 0 && text[start - 1] is 'E' or 'e' && (start == 1 || !IsIdentifierCharacter(text[start - 2]));
            for (var index = start + 1; index < text.Length; index++)
            {
                if (escapes && text[index] == '\\')
                {
                    index++;
                }
                else if (text[index] == character)
                {
                    // A doubled quote is one quote inside the text.
                    if (index + 1 < text.Length && text[index + 1] == character)
                    {
                        index++;
                        continue;
                    }

                    return index + 1;
                }
            }

            return text.Length;
        }

        if (character == '$' && (start == 0 || !IsIdentifierCharacter(text[start - 1])))
        {
            var tagEnd = text.IndexOf('$', start + 1);
            if (tagEnd > start && text.AsSpan(start + 1, tagEnd - start - 1).IndexOfAnyExcept(IdentifierCharacters) < 0 && !char.IsDigit(text[start + 1]))
            {
                var tag = text[start..(tagEnd + 1)];
                var close = text.IndexOf(tag, tagEnd + 1, StringComparison.Ordinal);
                return close < 0 ? text.Length : close + tag.Length;
            }
        }

        return start + 1;
    }

    private static readonly System.Buffers.SearchValues<char> IdentifierCharacters = System.Buffers.SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_");

    private static bool IsIdentifierCharacter(char character) => char.IsLetterOrDigit(character) || character is '_' or '$';

    public DatabaseModel Execute(DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        var diagnostics = model.Diagnostics.ToList();
        var tables = model.Tables.Values
            .Select(table => NormalizeTable(table, diagnostics))
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var views = model.Views.Values
            .Select(view => NormalizeView(view, diagnostics))
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var functions = model.Functions.Values
            .Select(function => NormalizeFunction(function, diagnostics))
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var procedures = model.Procedures.Values
            .Select(procedure => NormalizeProcedure(procedure, diagnostics))
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var indexes = model.Indexes.Values
            .Select(index => NormalizeIndex(index, diagnostics))
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var constraints = model.Constraints.Values
            .Select(constraint => NormalizeConstraint(constraint, diagnostics))
            .ToDictionary(static definition => definition.Key, Hkmast.Parser.SqlIdentifiers.NameComparer);

        return model with
        {
            Tables = tables,
            Views = views,
            Functions = functions,
            Procedures = procedures,
            Indexes = indexes,
            Constraints = constraints,
            Diagnostics = diagnostics,
        };
    }

    private TableDefinition NormalizeTable(TableDefinition table, List<SemanticDiagnostic> diagnostics)
        => table with
        {
            Columns = table.Columns.Select(column => NormalizeColumn(column, diagnostics)).ToArray(),
        };

    private ColumnDefinition NormalizeColumn(ColumnDefinition column, List<SemanticDiagnostic> diagnostics)
    {
        var normalizedNode = column.DefaultExpressionNode is null
            ? null
            : Placed(diagnostics, column.Location, () => NormalizeExpression(column.DefaultExpressionNode, diagnostics, column.Kind, column.Key));

        // A default is compared through DefaultExpressionCanonicalizer, not the expression tree: the tree drops the
        // quotes of string literals (so '0' and 0 render alike) and cannot see a cast. The raw text stays alongside
        // for deployment (G-56).
        return column with
        {
            DefaultExpressionNode = normalizedNode,
            NormalizedDefaultExpression = column.GetComparableDefaultExpression()
                ?? (normalizedNode is null ? column.NormalizedDefaultExpression : RenderExpression(normalizedNode)),
        };
    }

    private ViewDefinition NormalizeView(ViewDefinition view, List<SemanticDiagnostic> diagnostics)
    {
        // Stryker disable once conditional : the parser gives every view its body text, so a view's body is never blank
        var normalizedText = string.IsNullOrWhiteSpace(view.RawBodyExpression)
            ? null
            : NormalizeSqlStatement(view.RawBodyExpression);
        var normalizedNode =
            // Stryker disable once equality,conditional : the parser gives every view its body text, so a view's body is never blank
            normalizedText is null
            ? null
            : ExpressionNode.Simple(normalizedText, []);

        return view with
        {
            SelectExpressionNode = normalizedNode,
            // Stryker disable once conditional : the parser gives every view its body text, so a view's body is never blank
            NormalizedExpressions = normalizedText is null ? [] : [normalizedText],
        };
    }

    internal static string NormalizeSqlStatement(string sql)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sql);

        var result = new System.Text.StringBuilder(sql.Length);
        // Stryker disable once boolean : every branch that appends to an empty result first clears or ignores the pending space, which is only written after text
        var pendingWhitespace = false;

        for (var index = 0; index < sql.Length;)
        {
            if (char.IsWhiteSpace(sql[index]))
            {
                // Stryker disable once equality : a pending space is only written after text (AppendPendingWhitespace tests the length again), so setting it on an empty result changes nothing
                pendingWhitespace = result.Length > 0;
                index++;
                continue;
            }

            if (sql[index] == '-' && index + 1 < sql.Length && sql[index + 1] == '-')
            {
                index += 2;
                while (index < sql.Length && sql[index] is not '\r' and not '\n')
                {
                    index++;
                }

                // Stryker disable once equality : a line comment ends at a line break, which sets the pending space itself, or at the end, where nothing follows
                pendingWhitespace = result.Length > 0;
                continue;
            }

            if (sql[index] == '/' && index + 1 < sql.Length && sql[index + 1] == '*')
            {
                index += 2;
                var depth = 1;
                while (
                    // Stryker disable once equality : index <= sql.Length only lets an unterminated comment step one past the end, where the outer loop stops as it does at the end (depth's mutants are killed by tests)
                    index < sql.Length && depth > 0)
                {
                    if (index + 1 < sql.Length && sql[index] == '/' && sql[index + 1] == '*')
                    {
                        depth++;
                        index += 2;
                    }
                    else if (index + 1 < sql.Length && sql[index] == '*' && sql[index + 1] == '/')
                    {
                        depth--;
                        index += 2;
                    }
                    else
                    {
                        index++;
                    }
                }

                // Stryker disable once equality : a pending space is only written after text, so setting it on an empty result changes nothing (the < mutant is killed by a test)
                pendingWhitespace = result.Length > 0;
                continue;
            }

            if (sql[index] is '\'' or '"')
            {
                AppendPendingWhitespace(result, ref pendingWhitespace);
                var quote = sql[index++];
                result.Append(quote);
                while (index < sql.Length)
                {
                    var current = sql[index++];
                    result.Append(current);
                    if (current != quote)
                    {
                        continue;
                    }

                    // Stryker disable once equality : a doubled quote read as the end of one literal and the start of the next appends the same characters
                    if (index < sql.Length && sql[index] == quote)
                    {
                        result.Append(sql[index++]);
                        continue;
                    }

                    break;
                }

                continue;
            }

            if (sql[index] == '$')
            {
                var delimiterEnd = index + 1;
                while (delimiterEnd < sql.Length && (char.IsLetterOrDigit(sql[delimiterEnd]) || sql[delimiterEnd] == '_'))
                {
                    delimiterEnd++;
                }

                if (delimiterEnd < sql.Length && sql[delimiterEnd] == '$')
                {
                    AppendPendingWhitespace(result, ref pendingWhitespace);
                    var delimiter = sql[index..(delimiterEnd + 1)];
                    var closingDelimiter = sql.IndexOf(delimiter, delimiterEnd + 1, StringComparison.Ordinal);
                    // Stryker disable once equality : the search starts after the opening tag, so closingDelimiter is -1 or positive, never 0
                    var tokenEnd = closingDelimiter < 0 ? sql.Length : closingDelimiter + delimiter.Length;
                    result.Append(sql, index, tokenEnd - index);
                    index = tokenEnd;
                    continue;
                }
            }

            if (char.IsLetter(sql[index]) || sql[index] == '_')
            {
                AppendPendingWhitespace(result, ref pendingWhitespace);
                while (index < sql.Length && (char.IsLetterOrDigit(sql[index]) || sql[index] is '_' or '$'))
                {
                    result.Append(char.ToLowerInvariant(sql[index++]));
                }

                continue;
            }

            if (sql[index] is ',' or '(' or ')' or ';' or '.' or '+' or '-' or '*' or '/' or '%' or '=' or '<' or '>' or '!')
            {
                // Stryker disable once equality,statement,update,block : the result never ends in a space: a space is only appended right before the text that follows it (the >= mutant is killed by a test)
                while (result.Length > 0 && result[^1] == ' ')
                {
                    result.Length--;
                }

                result.Append(sql[index++]);
                pendingWhitespace = false;
                continue;
            }

            AppendPendingWhitespace(result, ref pendingWhitespace);
            result.Append(sql[index++]);
        }

        return result.ToString().Trim().TrimEnd(';');
    }

    private static void AppendPendingWhitespace(System.Text.StringBuilder result, ref bool pendingWhitespace)
    {
        if (pendingWhitespace &&
            // Stryker disable once equality : a space is only pending after text has been written
            result.Length > 0
            && result[^1] is not '(' and not ',' and not '.'
            and not '+' and not '-' and not '*' and not '/' and not '%'
            and not '=' and not '<' and not '>' and not '!')
        {
            result.Append(' ');
        }

        pendingWhitespace = false;
    }

    private FunctionDefinition NormalizeFunction(FunctionDefinition function, List<SemanticDiagnostic> diagnostics)
    {
        var normalizedNode = function.BodyExpressionNode is null
            ? null
            : Placed(diagnostics, function.Location, () => NormalizeExpression(function.BodyExpressionNode, diagnostics, function.Kind, function.Key));

        return function with
        {
            BodyExpressionNode = normalizedNode,
            NormalizedExpressions = normalizedNode is null ? [] : [RenderExpression(normalizedNode)],
        };
    }

    private ProcedureDefinition NormalizeProcedure(ProcedureDefinition procedure, List<SemanticDiagnostic> diagnostics)
    {
        var normalizedNode = procedure.BodyExpressionNode is null
            ? null
            : Placed(diagnostics, procedure.Location, () => NormalizeExpression(procedure.BodyExpressionNode, diagnostics, procedure.Kind, procedure.Key));

        return procedure with
        {
            BodyExpressionNode = normalizedNode,
            NormalizedExpressions = normalizedNode is null ? [] : [RenderExpression(normalizedNode)],
        };
    }

    private IndexDefinition NormalizeIndex(IndexDefinition index, List<SemanticDiagnostic> diagnostics)
    {
        var normalizedNode = index.PredicateExpressionNode is null
            ? null
            : Placed(diagnostics, index.Location, () => NormalizeExpression(index.PredicateExpressionNode, diagnostics, index.Kind, index.Key));

        return index with
        {
            PredicateExpressionNode = normalizedNode,
            NormalizedExpressions = normalizedNode is null ? [] : [RenderExpression(normalizedNode)],
        };
    }

    private ConstraintDefinition NormalizeConstraint(ConstraintDefinition constraint, List<SemanticDiagnostic> diagnostics)
    {
        var normalizedNode = constraint.CheckExpressionNode is null
            ? null
            : Placed(diagnostics, constraint.Location, () => NormalizeExpression(constraint.CheckExpressionNode, diagnostics, constraint.Kind, constraint.Key));

        return constraint with
        {
            CheckExpressionNode = normalizedNode,
            NormalizedExpressions = normalizedNode is null ? [] : [RenderExpression(normalizedNode)],
        };
    }

    private ExpressionNode NormalizeExpression(
        ExpressionNode node,
        List<SemanticDiagnostic> diagnostics,
        string ownerKind,
        string ownerKey)
    {
        // Stryker disable once statement,string,block : unreachable: ExpressionAstReader and ExpressionMappingPass give every node a kind
        if (string.IsNullOrWhiteSpace(node.Kind))
        {
            AddDiagnostic(diagnostics, $"{ownerKind} '{ownerKey}' contains a malformed expression node with no kind.", nameof(ExpressionNormalizationPass));
            return node;
        }

        return node.Kind switch
        {
            "Identifier" => NormalizeIdentifier(node),
            "FunctionCall" => NormalizeFunctionCall(node, diagnostics, ownerKind, ownerKey),
            // Stryker disable once string : unreachable: ExpressionAstReader builds no Operator node (an operator is a grouping node without text)
            "Operator" => NormalizeOperator(node, diagnostics, ownerKind, ownerKey),
            "Literal" => NormalizeLiteral(node),
            "SimpleExpression" => NormalizeComposite(node, diagnostics, ownerKind, ownerKey),
            _ => NormalizeUnknown(node, diagnostics, ownerKind, ownerKey),
        };
    }

    // A name is kept exactly as pg_query read it (G-471): an unquoted name is already folded, and a quoted one keeps its case and spaces, as
    // PostgreSQL compares it. Lower-casing it made "Amount" the missing column amount.
    private static ExpressionNode NormalizeIdentifier(ExpressionNode node)
        => node with
        {
            Children = [],
        };

    private ExpressionNode NormalizeFunctionCall(
        ExpressionNode node,
        List<SemanticDiagnostic> diagnostics,
        string ownerKind,
        string ownerKey)
    {
        var normalizedChildren = node.Children
            .Select(child => NormalizeExpression(child, diagnostics, ownerKind, ownerKey))
            .Where(static child => !IsEmptyNode(child))
            .SelectMany(static child => child.Kind == "SimpleExpression" &&
                // Stryker disable once equality : ExpressionAstReader adds a grouping node only when it has children (the < mutant is killed by a test)
                child.Children.Count > 0 ? child.Children : [child])
            .ToArray();

        return node with
        {
            // Stryker disable once string : NormalizeIdentifier does not read the kind
            Text = NormalizeIdentifier(node with { Kind = "Identifier" }).Text,
            Children = normalizedChildren,
        };
    }

    // Stryker disable once all : unreachable: ExpressionAstReader builds no Operator node (an operator is a grouping node without text)
    private ExpressionNode NormalizeOperator(
        ExpressionNode node,
        List<SemanticDiagnostic> diagnostics,
        string ownerKind,
        string ownerKey)
    {
        var normalizedOperator = node.Text.Trim().ToLowerInvariant();
        var normalizedChildren = node.Children
            .Select(child => NormalizeExpression(child, diagnostics, ownerKind, ownerKey))
            .Where(static child => !IsEmptyNode(child))
            .ToArray();

        var flattenedChildren = new List<ExpressionNode>();
        foreach (var child in normalizedChildren)
        {
            if (child.Kind == "Operator" && string.Equals(child.Text, normalizedOperator, StringComparison.OrdinalIgnoreCase))
            {
                flattenedChildren.AddRange(child.Children);
            }
            else
            {
                flattenedChildren.Add(child);
            }
        }

        return node with
        {
            Text = normalizedOperator,
            Children = flattenedChildren.ToArray(),
        };
    }

    private ExpressionNode NormalizeLiteral(ExpressionNode node)
    {
        var trimmed = node.Text.Trim();

        // Stryker disable once logical : a literal is quoted at both ends or holds no quote at all (ExpressionAstReader writes a string as '...', and a number, a boolean, or NULL bare)
        if (trimmed.Length >= 2 && trimmed[0] == '\'' && trimmed[^1] == '\'')
        {
            // ExpressionAstReader writes the constant's value between the quotes as it is, not doubled, so it is taken as it is (G-480: 'a''b' read as a'b,
            // which made a value with two quotes in a row the same as one with one).
            trimmed = trimmed[1..^1];
        }
        // Stryker disable once logical,string : ExpressionAstReader writes a boolean as true or false, already in lower case
        else if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase)
              || string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
        // Stryker disable once block : ExpressionAstReader writes a boolean as true or false, already in lower case
        {
            trimmed = trimmed.ToLowerInvariant();
        }
        else if (decimal.TryParse(trimmed, NumberStyles.Number, CultureInfo.InvariantCulture, out var decimalValue))
        {
            trimmed = decimalValue.ToString(CultureInfo.InvariantCulture);
        }

        return node with
        {
            Text = trimmed,
            Children = [],
        };
    }

    private ExpressionNode NormalizeComposite(
        ExpressionNode node,
        List<SemanticDiagnostic> diagnostics,
        string ownerKind,
        string ownerKey)
    {
        var normalizedChildren = node.Children
            .Select(child => NormalizeExpression(child, diagnostics, ownerKind, ownerKey))
            .Where(static child => !IsEmptyNode(child))
            .ToArray();

        var flattenedChildren = new List<ExpressionNode>();
        foreach (var child in normalizedChildren)
        {
            if (child.Kind == node.Kind)
            {
                flattenedChildren.AddRange(child.Children);
            }
            else
            {
                flattenedChildren.Add(child);
            }
        }

        return node with
        {
            Text = NormalizeCompositeText(node.Text),
            Children = flattenedChildren.ToArray(),
        };
    }

    // Stryker disable once block : unreachable: ExpressionAstReader and ExpressionMappingPass make only the five kinds above
    private ExpressionNode NormalizeUnknown(
        ExpressionNode node,
        List<SemanticDiagnostic> diagnostics,
        string ownerKind,
        string ownerKey)
    {
        // Stryker disable once statement,string : unreachable: ExpressionAstReader and ExpressionMappingPass make only the five kinds above
        AddDiagnostic(diagnostics, $"{ownerKind} '{ownerKey}' contains unknown expression kind '{node.Kind}'.", nameof(ExpressionNormalizationPass));
        return NormalizeComposite(node, diagnostics, ownerKind, ownerKey);
    }

    internal static string RenderExpression(ExpressionNode node)
        => node.Kind switch
        {
            "FunctionCall" => $"{node.Text}({string.Join(", ", node.Children.Select(RenderExpression))})",
            // Stryker disable once string : unreachable: ExpressionAstReader builds no Operator node
            "Operator" => string.Join($" {node.Text} ", node.Children.Select(RenderExpression)),
            "SimpleExpression" when node.Children.Count > 0 => string.Join(", ", node.Children.Select(RenderExpression)),
            _ => node.Text,
        };

    private static string NormalizeCompositeText(string value) => CollapseWhiteSpace(value);

    private static bool IsEmptyNode(ExpressionNode node)
        => string.IsNullOrWhiteSpace(node.Text) && node.Children.Count == 0;

    /// <summary>Runs <paramref name="normalize"/>, giving what it reports without a place the place of the object it normalizes (G-309e).</summary>
    private static T Placed<T>(List<SemanticDiagnostic> diagnostics, SemanticLocation? location, Func<T> normalize)
    {
        var start = diagnostics.Count;
        var result = normalize();
        // Stryker disable once statement : the only diagnostics this pass makes are for nodes without a kind or of an unknown kind, which ExpressionAstReader never builds
        SemanticDiagnostics.PlaceFrom(diagnostics, start, location);
        return result;
    }

    private static void AddDiagnostic(List<SemanticDiagnostic> diagnostics, string message, string source, SemanticLocation? location = null)
        => diagnostics.Add(SemanticDiagnostics.Warning(message, location, source));
}
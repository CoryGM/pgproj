using System.Text.Json;

namespace PgProj.Integration.Tests.Fuzz;

/// <summary>A span of a file's text, start inclusive and end exclusive, in characters.</summary>
internal readonly record struct FuzzSpan(int Start, int End);

/// <summary>A constraint written on a column or on the table: its kind (<c>CONSTR_CHECK</c> and so on), its name when it has one, and where it is.</summary>
internal sealed record FuzzConstraint(string Kind, string? Name, FuzzSpan Span, JsonElement Node);

/// <summary>A column of a <c>CREATE TABLE</c>: its name, its type's last name (<c>int4</c>, <c>text</c>, <c>status</c>), whether it is an array, where its type is written, and its constraints.</summary>
internal sealed record FuzzColumn(string Name, string TypeName, bool IsArray, FuzzSpan Element, FuzzSpan Type, IReadOnlyList<FuzzConstraint> Constraints)
{
    public bool Has(string kind) => Constraints.Any(constraint => constraint.Kind == kind);

    /// <summary>A key, identity, or generated column: no default, nullability, or type edit is tried on it.</summary>
    public bool IsSpecial => Has("CONSTR_PRIMARY") || Has("CONSTR_IDENTITY") || Has("CONSTR_GENERATED") || TypeName is "serial" or "bigserial" or "smallserial";
}

/// <summary>
/// A <c>CREATE TABLE</c> with a list of elements (columns and table constraints; not <c>PARTITION OF</c> or <c>OF type</c>): each element's span is found among the
/// lexer's tokens (the commas and parens at the list's own depth), and each column's type and constraints from the parse tree's locations.
/// </summary>
internal sealed class FuzzTable
{
    private FuzzTable(FuzzStatement statement, string name, IReadOnlyList<FuzzSpan> elements, IReadOnlyList<FuzzColumn> columns, IReadOnlyList<(int Element, FuzzConstraint Constraint)> constraints)
    {
        Statement = statement;
        Name = name;
        Elements = elements;
        Columns = columns;
        TableConstraints = constraints;
    }

    public FuzzStatement Statement { get; }

    /// <summary>The table's name as written: <c>schema.name</c> or <c>name</c>.</summary>
    public string Name { get; }

    /// <summary>Every element of the list, in order.</summary>
    public IReadOnlyList<FuzzSpan> Elements { get; }

    public IReadOnlyList<FuzzColumn> Columns { get; }

    /// <summary>The table constraints, with the index of their element.</summary>
    public IReadOnlyList<(int Element, FuzzConstraint Constraint)> TableConstraints { get; }

    /// <summary>The table's one-column primary key, when it has one: the column.</summary>
    public FuzzColumn? SingleKey
    {
        get
        {
            var inline = Columns.Where(static column => column.Has("CONSTR_PRIMARY")).ToArray();
            if (inline.Length == 1)
            {
                return inline[0];
            }

            var keys = TableConstraints.Where(static c => c.Constraint.Kind == "CONSTR_PRIMARY").Select(static c => c.Constraint.Node.Names("keys")).ToArray();
            return keys is [[var key]] ? Columns.FirstOrDefault(column => column.Name == key) : null;
        }
    }

    public FuzzColumn? Column(string name) => Columns.FirstOrDefault(column => column.Name == name);

    public static FuzzTable? Read(FuzzStatement statement)
    {
        var node = statement.Node;
        if (statement.Kind != "CreateStmt" || node.Obj("partbound") is not null || node.Obj("ofTypename") is not null || node.Obj("relation") is not { } relation)
        {
            return null;
        }

        var items = node.Arr("tableElts").ToArray();
        var spans = ElementSpans(statement);
        if (spans is null || spans.Count != items.Length)
        {
            return null;
        }

        var columns = new List<FuzzColumn>();
        var constraints = new List<(int, FuzzConstraint)>();
        for (var i = 0; i < items.Length; i++)
        {
            var (kind, item) = items[i].Unwrap();
            if (kind == "ColumnDef")
            {
                columns.Add(ReadColumn(statement, item, spans[i]));
            }
            else if (kind == "Constraint")
            {
                constraints.Add((i, new FuzzConstraint(item.Str("contype") ?? string.Empty, item.Str("conname"), spans[i], item)));
            }
        }

        return new FuzzTable(statement, relation.Relation(), spans, columns, constraints);
    }

    private static FuzzColumn ReadColumn(FuzzStatement statement, JsonElement column, FuzzSpan element)
    {
        var typeName = column.Obj("typeName") ?? default;
        var marks = column.Arr("constraints")
            .Select(static wrapped => wrapped.Unwrap().Node)
            .Select(constraint => (Start: statement.CharAt(constraint.Int("location") ?? 0), Node: constraint))
            .OrderBy(static mark => mark.Start)
            .ToList();
        var collation = column.Obj("collClause") is { } clause ? statement.CharAt(clause.Int("location") ?? 0) : (int?)null;

        var constraints = new List<FuzzConstraint>();
        for (var i = 0; i < marks.Count; i++)
        {
            var end = i + 1 < marks.Count ? marks[i + 1].Start : element.End;
            constraints.Add(new FuzzConstraint(marks[i].Node.Str("contype") ?? string.Empty, marks[i].Node.Str("conname"), Trim(statement.FileText, marks[i].Start, end), marks[i].Node));
        }

        var typeStart = statement.CharAt(typeName.Int("location") ?? 0);
        var typeEnd = new[] { marks.Count > 0 ? marks[0].Start : element.End, collation ?? element.End }.Min();
        return new FuzzColumn(
            column.Str("colname") ?? string.Empty,
            typeName.Names("names").LastOrDefault() ?? string.Empty,
            typeName.Arr("arrayBounds").Any(),
            element,
            Trim(statement.FileText, typeStart, typeEnd),
            constraints);
    }

    /// <summary>The span from <paramref name="start"/> to <paramref name="end"/> without the white space at its end.</summary>
    public static FuzzSpan Trim(string text, int start, int end)
    {
        while (end > start && char.IsWhiteSpace(text[end - 1]))
        {
            end--;
        }

        return new FuzzSpan(start, end);
    }

    /// <summary>The elements between the first paren of the statement and the paren that closes it, split at the commas at that depth.</summary>
    private static List<FuzzSpan>? ElementSpans(FuzzStatement statement)
    {
        var depths = statement.Depths();
        var open = Enumerable.Range(0, statement.Tokens.Count).FirstOrDefault(i => statement.Token(i) == "(" && depths[i] == 0, -1);
        if (open < 0)
        {
            return null;
        }

        var spans = new List<FuzzSpan>();
        var first = -1;
        for (var i = open + 1; i < statement.Tokens.Count; i++)
        {
            var token = statement.Token(i);
            var atList = depths[i] == 1;
            if (atList && token == ",")
            {
                spans.Add(new FuzzSpan(statement.Tokens[first].Start, statement.Tokens[i - 1].End));
                first = -1;
            }
            else if (depths[i] == 0 && token == ")")
            {
                if (first >= 0)
                {
                    spans.Add(new FuzzSpan(statement.Tokens[first].Start, statement.Tokens[i - 1].End));
                }

                return spans;
            }
            else if (first < 0)
            {
                first = i;
            }
        }

        return null;
    }
}

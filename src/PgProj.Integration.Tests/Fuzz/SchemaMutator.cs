using System.Text.Json;

namespace PgProj.Integration.Tests.Fuzz;

/// <summary>
/// One edit to a project (G-419), named by what it changes rather than where, so it can be applied again to the project as it stands after other edits, or
/// without them when a failing case is shrunk: <see cref="Target"/> is a table, view, index, function, or statement as written, <see cref="Detail"/> what in it
/// (a column, a constraint), and <see cref="Sql"/> the text it adds.
/// </summary>
internal sealed record FuzzEdit(string Kind, string Target, string Detail = "", string Sql = "")
{
    public override string ToString()
        => string.Join(" ", new[] { Kind, Target, Detail, Sql.Length > 0 ? $"`{Sql}`" : string.Empty }.Where(static part => part.Length > 0));
}

/// <summary>
/// Makes random edits to a project's SQL and applies them (G-419). Every edit is made in the text, at the places PgQuery's parse tree and PostgreSQL's lexer
/// give, and the file is parsed again after it: an edit that does not parse, or whose target is gone, is not applied. Whether PostgreSQL accepts the edited
/// project is the runner's question, not this class's.
/// </summary>
internal static class SchemaMutator
{
    private static readonly string[] Kinds =
    [
        "AddColumn", "DropColumn", "ChangeType", "ToggleNotNull", "SetDefault", "DropDefault", "AddConstraint", "DropConstraint", "ChangeConstraint",
        "AddIndex", "DropIndex", "ToggleUnique", "ToggleIndexWhere", "AddViewColumn", "PrependViewColumn", "DropViewColumn", "ChangeVolatility",
        "ToggleStrict", "SetCost", "ChangeBody", "DropStatement", "Rename", "AddTable",
    ];

    /// <summary>The types a column of each type can change to with an assignment cast, so <c>ALTER COLUMN ... TYPE</c> needs no <c>USING</c>.</summary>
    private static readonly Dictionary<string, string[]> TypeChanges = new(StringComparer.Ordinal)
    {
        ["int2"] = ["integer", "bigint", "numeric", "text"],
        ["int4"] = ["bigint", "smallint", "numeric(12,2)", "text", "double precision"],
        ["int8"] = ["integer", "numeric", "text"],
        ["numeric"] = ["bigint", "numeric(14,4)", "double precision", "text"],
        ["float8"] = ["numeric", "text"],
        ["text"] = ["varchar(200)"],
        ["varchar"] = ["text", "varchar(250)"],
        ["bpchar"] = ["text"],
        ["timestamp"] = ["timestamptz", "date", "text"],
        ["timestamptz"] = ["timestamp", "text"],
        ["date"] = ["timestamp", "timestamptz", "text"],
        ["bool"] = ["text"],
    };

    private static readonly string[] NewColumnTypes = ["integer", "bigint", "text", "varchar(50)", "numeric(10,2)", "boolean", "timestamptz", "date", "jsonb"];

    /// <summary>A random edit that applies to <paramref name="project"/>, or null when none was found in a few tries.</summary>
    public static FuzzEdit? Propose(FuzzProject project, Random random)
    {
        var inventory = Inventory.Of(project);
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (Candidate(inventory, Kinds[random.Next(Kinds.Length)], random) is { } edit && Apply(project, edit) is not null)
            {
                return edit;
            }
        }

        return null;
    }

    /// <summary>The edits applied in order; one that no longer applies is passed over.</summary>
    public static FuzzProject ApplyAll(FuzzProject project, IEnumerable<FuzzEdit> edits)
        => edits.Aggregate(project, static (current, edit) => Apply(current, edit) ?? current);

    /// <summary><paramref name="project"/> with <paramref name="edit"/> made, or null when its target is gone or the edited file does not parse.</summary>
    public static FuzzProject? Apply(FuzzProject project, FuzzEdit edit)
    {
        var inventory = Inventory.Of(project);
        var change = edit.Kind switch
        {
            "Rename" => RenameEverywhere(project, edit.Target, edit.Detail),
            _ => Change(inventory, edit) is { } single ? project.With(single.Path, single.Text) : null,
        };

        if (change is null || change == project)
        {
            return null;
        }

        foreach (var (path, text) in change.Files)
        {
            if (!project.Files.TryGetValue(path, out var before) || before != text)
            {
                if (FuzzStatement.Parse(path, text) is null)
                {
                    return null;
                }
            }
        }

        return change;
    }

    private static FuzzEdit? Candidate(Inventory inventory, string kind, Random random)
    {
        T? Pick<T>(IReadOnlyList<T> items) where T : class => items.Count == 0 ? null : items[random.Next(items.Count)];
        string Name(string prefix) => $"fz_{prefix}{random.Next(100000)}";

        var table = Pick(inventory.Tables);
        // A partition's columns are its parent's: PostgreSQL refuses to add, drop, or retype one on the partition.
        var reshapable = table is not null && !inventory.Partitions.Contains(table.Name);
        var plain = table is null ? null : Pick(table.Columns.Where(static column => !column.IsSpecial && !column.IsArray).ToArray());
        switch (kind)
        {
            case "AddColumn" when table is not null && reshapable:
            {
                var name = Name("c");
                var key = Pick(inventory.Tables.Where(static t => t.SingleKey is not null).ToArray());
                var choice = random.Next(6);
                var sql = choice switch
                {
                    0 when key is not null => $"{name} {KeyType(key.SingleKey!)} REFERENCES {key.Name} ({key.SingleKey!.Name})",
                    1 => $"{name} integer NOT NULL DEFAULT {random.Next(100)}",
                    2 => $"{name} text DEFAULT 'fz'",
                    3 => $"{name} integer CHECK ({name} >= 0)",
                    4 => $"{name} text UNIQUE",
                    _ => $"{name} {NewColumnTypes[random.Next(NewColumnTypes.Length)]}",
                };
                return new FuzzEdit(kind, table.Name, Sql: sql);
            }

            case "DropColumn" when table is not null && reshapable && table.Columns.Count > 1:
                return new FuzzEdit(kind, table.Name, Pick(table.Columns)!.Name);
            case "ChangeType" when plain is not null && reshapable && TypeChanges.TryGetValue(plain.TypeName, out var targets):
                return new FuzzEdit(kind, table!.Name, plain.Name, targets[random.Next(targets.Length)]);
            case "ToggleNotNull" when plain is not null:
                return new FuzzEdit(kind, table!.Name, plain.Name);
            case "SetDefault" when plain is not null && Literal(plain.TypeName, random) is { } literal:
                return new FuzzEdit(kind, table!.Name, plain.Name, literal);
            case "DropDefault" when table is not null && Pick(table.Columns.Where(static column => column.Has("CONSTR_DEFAULT")).ToArray()) is { } defaulted:
                return new FuzzEdit(kind, table.Name, defaulted.Name);
            case "AddConstraint" when plain is not null:
            {
                var named = random.Next(2) == 0 ? $"CONSTRAINT {Name("k")} " : string.Empty;
                var check = Numeric(plain.TypeName) ? $"{plain.Name} >= 0" : $"{plain.Name} IS NOT NULL OR {plain.Name} IS NULL";
                return new FuzzEdit(kind, table!.Name, Sql: random.Next(3) == 0 ? $"{named}UNIQUE ({plain.Name})" : $"{named}CHECK ({check})");
            }

            case "DropConstraint" or "ChangeConstraint" when table is not null:
            {
                var ids = ConstraintIds(table).Where(id => kind == "DropConstraint" || id.Kind is "CONSTR_CHECK" or "CONSTR_FOREIGN").Select(static id => id.Id).ToArray();
                return Pick(ids) is { } id ? new FuzzEdit(kind, table.Name, id) : null;
            }

            case "AddIndex" when plain is not null:
            {
                var unique = random.Next(4) == 0 ? "UNIQUE " : string.Empty;
                var order = random.Next(3) == 0 ? " DESC" : string.Empty;
                var where = random.Next(3) == 0 ? $" WHERE {plain.Name} IS NOT NULL" : string.Empty;
                return new FuzzEdit(kind, table!.Name, Sql: $"CREATE {unique}INDEX {Name("ix")} ON {table.Name} ({plain.Name}{order}){where}");
            }

            case "DropIndex" or "ToggleUnique" or "ToggleIndexWhere" when Pick(inventory.Indexes) is { } index:
                return new FuzzEdit(kind == "DropIndex" ? "DropStatement" : kind, kind == "DropIndex" ? $"index {index.Node.Str("idxname")}" : index.Node.Str("idxname")!);
            case "AddViewColumn" or "PrependViewColumn" when Pick(inventory.Views) is { } view:
                return new FuzzEdit(kind, Key(view)!, Sql: $"{random.Next(100)} AS {Name("v")}");
            case "DropViewColumn" when Pick(inventory.Views) is { } view && Targets(view).Length > 1:
                return new FuzzEdit(kind, Key(view)!, random.Next(Targets(view).Length).ToString(System.Globalization.CultureInfo.InvariantCulture));
            case "ChangeVolatility" when Pick(inventory.Functions) is { } function:
                return new FuzzEdit(kind, Key(function)!, Sql: new[] { "IMMUTABLE", "STABLE", "VOLATILE" }[random.Next(3)]);
            case "ToggleStrict" when Pick(inventory.Functions) is { } function:
                return new FuzzEdit(kind, Key(function)!);
            case "SetCost" when Pick(inventory.Functions) is { } function:
                return new FuzzEdit(kind, Key(function)!, Sql: (1 + random.Next(500)).ToString(System.Globalization.CultureInfo.InvariantCulture));
            case "ChangeBody" when Pick(inventory.Functions) is { } function:
                return new FuzzEdit(kind, Key(function)!, Sql: $"-- {Name("edit")}");
            case "DropStatement" when Pick(inventory.Statements.Where(static statement => Key(statement) is not null).ToArray()) is { } statement:
                return new FuzzEdit(kind, Key(statement)!);
            case "Rename" when Pick(inventory.Names) is { } name:
                return new FuzzEdit(kind, name, $"{name}_fz{random.Next(1000)}");
            case "AddTable" when table is not null:
            {
                var key = table.SingleKey;
                var schema = table.Name.Contains('.', StringComparison.Ordinal) ? table.Name[..(table.Name.IndexOf('.', StringComparison.Ordinal) + 1)] : string.Empty;
                var reference = key is null || random.Next(2) == 0 ? string.Empty : $", ref_id {KeyType(key)} REFERENCES {table.Name} ({key.Name})";
                return new FuzzEdit(kind, table.Name, Sql: $"CREATE TABLE {schema}{Name("t")} (id integer PRIMARY KEY, label text NOT NULL{reference})");
            }

            default:
                return null;
        }
    }

    private static (string Path, string Text)? Change(Inventory inventory, FuzzEdit edit)
    {
        if (edit.Kind == "DropStatement")
        {
            var statement = inventory.Statements.FirstOrDefault(s => Key(s) == edit.Target);
            return statement is null ? null : (statement.Path, Cut(statement.FileText, statement.Start, statement.AfterSemicolon()));
        }

        if (edit.Kind is "ToggleUnique" or "ToggleIndexWhere")
        {
            return inventory.Indexes.FirstOrDefault(s => s.Node.Str("idxname") == edit.Target) is { } index ? ChangeIndex(index, edit.Kind) : null;
        }

        if (edit.Kind is "AddViewColumn" or "PrependViewColumn" or "DropViewColumn")
        {
            return inventory.Views.FirstOrDefault(s => Key(s) == edit.Target) is { } view ? ChangeView(view, edit) : null;
        }

        if (edit.Kind is "ChangeVolatility" or "ToggleStrict" or "SetCost" or "ChangeBody")
        {
            return inventory.Functions.FirstOrDefault(s => Key(s) == edit.Target) is { } function ? ChangeFunction(function, edit) : null;
        }

        var table = inventory.Tables.FirstOrDefault(t => t.Name == edit.Target);
        if (table is null)
        {
            return null;
        }

        var text = table.Statement.FileText;
        var path = table.Statement.Path;
        var column = table.Column(edit.Detail);
        switch (edit.Kind)
        {
            case "AddColumn" or "AddConstraint":
                return (path, text.Insert(table.Elements[^1].End, $",\n    {edit.Sql}"));
            case "DropColumn" when column is not null:
                return (path, RemoveElement(text, table.Elements, table.Elements.ToList().IndexOf(column.Element)));
            case "ChangeType" when column is not null:
                return (path, Replace(text, column.Type, edit.Sql));
            case "ToggleNotNull" when column is not null:
                return column.Constraints.FirstOrDefault(static c => c.Kind == "CONSTR_NOTNULL") is { } notNull
                    ? (path, CutWithSpaceBefore(text, notNull.Span))
                    : (path, text.Insert(column.Element.End, " NOT NULL"));
            case "SetDefault" when column is not null:
                return column.Constraints.FirstOrDefault(static c => c.Kind == "CONSTR_DEFAULT") is { } existing
                    ? (path, Replace(text, existing.Span, $"DEFAULT {edit.Sql}"))
                    : (path, text.Insert(column.Element.End, $" DEFAULT {edit.Sql}"));
            case "DropDefault" when column?.Constraints.FirstOrDefault(static c => c.Kind == "CONSTR_DEFAULT") is { } dropped:
                return (path, CutWithSpaceBefore(text, dropped.Span));
            case "DropConstraint" or "ChangeConstraint":
            {
                var found = ConstraintIds(table).FirstOrDefault(id => id.Id == edit.Detail);
                if (found.Id is null)
                {
                    return null;
                }

                if (edit.Kind == "ChangeConstraint")
                {
                    return ChangeConstraint(table.Statement, found.Constraint) is { } changed ? (path, changed) : null;
                }

                return found.Element is { } element ? (path, RemoveElement(text, table.Elements, element)) : (path, CutWithSpaceBefore(text, found.Constraint.Span));
            }

            case "AddIndex" or "AddTable":
            {
                var after = table.Statement.AfterSemicolon();
                return (path, text.Insert(after, $"\n\n{edit.Sql};"));
            }

            default:
                return null;
        }
    }

    /// <summary>Each constraint of a table with an id that finds it again: its name, or where it is and its kind and place among those.</summary>
    private static IEnumerable<(string Id, string Kind, FuzzConstraint Constraint, int? Element)> ConstraintIds(FuzzTable table)
    {
        static bool Droppable(string kind) => kind is "CONSTR_CHECK" or "CONSTR_UNIQUE" or "CONSTR_FOREIGN" or "CONSTR_PRIMARY";
        foreach (var column in table.Columns)
        {
            foreach (var group in column.Constraints.Where(static c => Droppable(c.Kind)).GroupBy(static c => c.Kind))
            {
                var n = 0;
                foreach (var constraint in group)
                {
                    yield return (constraint.Name is { } name ? $"constraint {name}" : $"{column.Name}:{group.Key}:{n}", group.Key, constraint, null);
                    n++;
                }
            }
        }

        foreach (var group in table.TableConstraints.Where(static c => Droppable(c.Constraint.Kind)).GroupBy(static c => c.Constraint.Kind))
        {
            var n = 0;
            foreach (var (element, constraint) in group)
            {
                yield return (constraint.Name is { } name ? $"constraint {name}" : $"table:{group.Key}:{n}", group.Key, constraint, element);
                n++;
            }
        }
    }

    /// <summary>A check gets <c>AND true</c> in its condition; a foreign key becomes deferrable, or stops being.</summary>
    private static string? ChangeConstraint(FuzzStatement statement, FuzzConstraint constraint)
    {
        var text = statement.FileText;
        var tokens = Enumerable.Range(0, statement.Tokens.Count)
            .Where(i => statement.Tokens[i].Start >= constraint.Span.Start && statement.Tokens[i].End <= constraint.Span.End)
            .ToArray();
        if (constraint.Kind == "CONSTR_CHECK")
        {
            var close = tokens.LastOrDefault(i => statement.Token(i) == ")", -1);
            return close < 0 ? null : text.Insert(statement.Tokens[close].Start, " AND true");
        }

        var deferrable = tokens.FirstOrDefault(i => statement.Token(i).Equals("DEFERRABLE", StringComparison.OrdinalIgnoreCase), -1);
        if (deferrable < 0)
        {
            return text.Insert(constraint.Span.End, " DEFERRABLE INITIALLY DEFERRED");
        }

        var last = tokens.Last();
        return CutWithSpaceBefore(text, new FuzzSpan(statement.Tokens[deferrable].Start, statement.Tokens[last].End));
    }

    private static (string Path, string Text)? ChangeIndex(FuzzStatement index, string kind)
    {
        var text = index.FileText;
        var depths = index.Depths();
        if (kind == "ToggleUnique")
        {
            return index.Token(1).Equals("UNIQUE", StringComparison.OrdinalIgnoreCase)
                ? (index.Path, Cut(text, index.Tokens[1].Start, index.Tokens[2].Start))
                : (index.Path, text.Insert(index.Tokens[1].Start, "UNIQUE "));
        }

        var where = Enumerable.Range(0, index.Tokens.Count).FirstOrDefault(i => depths[i] == 0 && index.Token(i).Equals("WHERE", StringComparison.OrdinalIgnoreCase), -1);
        if (where >= 0)
        {
            return (index.Path, CutWithSpaceBefore(text, new FuzzSpan(index.Tokens[where].Start, index.End)));
        }

        var first = index.Node.Arr("indexParams").Select(static p => p.Unwrap().Node.Str("name")).FirstOrDefault();
        return first is null ? null : (index.Path, text.Insert(index.End, $" WHERE {first} IS NOT NULL"));
    }

    private static (string Path, string Text)? ChangeView(FuzzStatement view, FuzzEdit edit)
    {
        var targets = Targets(view);
        if (targets.Length == 0)
        {
            return null;
        }

        var text = view.FileText;
        var depths = view.Depths();
        var last = targets[^1];
        var from = Enumerable.Range(0, view.Tokens.Count)
            .FirstOrDefault(i => depths[i] == 0 && view.Tokens[i].Start > last && view.Token(i).Equals("FROM", StringComparison.OrdinalIgnoreCase), -1);
        var listEnd = FuzzTable.Trim(text, last, from < 0 ? view.End : view.Tokens[from].Start).End;
        switch (edit.Kind)
        {
            case "AddViewColumn":
                return (view.Path, text.Insert(listEnd, $", {edit.Sql}"));
            case "PrependViewColumn":
                return (view.Path, text.Insert(targets[0], $"{edit.Sql}, "));
            default:
            {
                var index = int.Parse(edit.Detail, System.Globalization.CultureInfo.InvariantCulture);
                if (index >= targets.Length || targets.Length < 2)
                {
                    return null;
                }

                if (index < targets.Length - 1)
                {
                    return (view.Path, Cut(text, targets[index], targets[index + 1]));
                }

                var comma = Enumerable.Range(0, view.Tokens.Count).LastOrDefault(i => depths[i] == 0 && view.Token(i) == "," && view.Tokens[i].Start < last, -1);
                return comma < 0 ? null : (view.Path, Cut(text, view.Tokens[comma].Start, listEnd));
            }
        }
    }

    private static (string Path, string Text)? ChangeFunction(FuzzStatement function, FuzzEdit edit)
    {
        var text = function.FileText;
        var depths = function.Depths();
        int Find(params string[] words) => Enumerable.Range(0, function.Tokens.Count)
            .FirstOrDefault(i => depths[i] == 0 && words.Any(word => function.Token(i).Equals(word, StringComparison.OrdinalIgnoreCase)), -1);
        switch (edit.Kind)
        {
            case "ChangeVolatility":
            {
                var existing = Find("IMMUTABLE", "STABLE", "VOLATILE");
                return existing >= 0
                    ? (function.Path, Replace(text, new FuzzSpan(function.Tokens[existing].Start, function.Tokens[existing].End), edit.Sql))
                    : (function.Path, text.Insert(function.End, $" {edit.Sql}"));
            }

            case "ToggleStrict":
            {
                var strict = Find("STRICT");
                return strict >= 0
                    ? (function.Path, CutWithSpaceBefore(text, new FuzzSpan(function.Tokens[strict].Start, function.Tokens[strict].End)))
                    : (function.Path, text.Insert(function.End, " STRICT"));
            }

            case "SetCost":
                return Find("COST") >= 0 ? null : (function.Path, text.Insert(function.End, $" COST {edit.Sql}"));
            default:
            {
                // A line in the body, before its closing delimiter: the body is another text, whatever its language.
                var body = Enumerable.Range(0, function.Tokens.Count).FirstOrDefault(i => function.Token(i).StartsWith('$'), -1);
                if (body < 0)
                {
                    return null;
                }

                var token = function.Token(body);
                var tag = token[..(token.IndexOf('$', 1) + 1)];
                return (function.Path, text.Insert(function.Tokens[body].End - tag.Length, $"\n{edit.Sql}\n"));
            }
        }
    }

    /// <summary>
    /// Every unquoted identifier spelled <paramref name="from"/> (in any case), and every quoted one spelled exactly so, becomes <paramref name="to"/>, in every
    /// file: a rename that the objects using the name follow. Words in strings, comments, and bodies are not tokens of their own, so they are left as they are.
    /// </summary>
    private static FuzzProject? RenameEverywhere(FuzzProject project, string from, string to)
    {
        var result = project;
        foreach (var (path, text) in project.Files)
        {
            if (PgProj.Parser.SqlLexer.Tokens(text) is not { } tokens)
            {
                return null;
            }

            var output = new System.Text.StringBuilder(text.Length);
            var copied = 0;
            foreach (var (start, end) in tokens)
            {
                var token = text.AsSpan(start, end - start);
                var replacement = token.Equals(from, StringComparison.OrdinalIgnoreCase) && (char.IsLetter(token[0]) || token[0] == '_')
                    ? to
                    : token.SequenceEqual($"\"{from}\"") ? $"\"{to}\"" : null;
                if (replacement is not null)
                {
                    output.Append(text, copied, start - copied).Append(replacement);
                    copied = end;
                }
            }

            result = result.With(path, output.Append(text, copied, text.Length - copied).ToString());
        }

        return result;
    }

    private static string KeyType(FuzzColumn key)
        => key.TypeName switch
        {
            "int8" or "bigserial" => "bigint",
            "int2" or "smallserial" => "smallint",
            "int4" or "serial" => "integer",
            _ => key.TypeName,
        };

    private static bool Numeric(string type) => type is "int2" or "int4" or "int8" or "numeric" or "float4" or "float8";

    private static string? Literal(string type, Random random)
        => type switch
        {
            _ when Numeric(type) => random.Next(100).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "text" or "varchar" or "bpchar" => "'fz'",
            "bool" => random.Next(2) == 0 ? "true" : "false",
            "timestamp" or "timestamptz" => "now()",
            "date" => "CURRENT_DATE",
            _ => null,
        };

    /// <summary>The start of each entry of a view's select list, from the parse tree; empty for a set operation or a view the fuzzer does not read.</summary>
    private static int[] Targets(FuzzStatement view)
    {
        if (view.Node.Obj("query") is not { } q || q.Obj("SelectStmt") is not { } select || select.Str("op") is { } op && op != "SETOP_NONE")
        {
            return [];
        }

        return select.Arr("targetList").Select(target => view.CharAt(target.Unwrap().Node.Int("location") ?? 0)).ToArray();
    }

    /// <summary>A statement's name for an edit: its kind and the name it creates; null for a statement the fuzzer does not drop.</summary>
    public static string? Key(FuzzStatement statement)
        => statement.Kind switch
        {
            "CreateStmt" when statement.Node.Obj("relation") is { } relation => $"table {relation.Relation()}",
            "ViewStmt" when statement.Node.Obj("view") is { } view => $"view {view.Relation()}",
            "CreateTableAsStmt" when statement.Node.Str("objtype") == "OBJECT_MATVIEW" && statement.Node.Obj("into")?.Obj("rel") is { } rel => $"materialized view {rel.Relation()}",
            "IndexStmt" when statement.Node.Str("idxname") is { } name => $"index {name}",
            "CreateFunctionStmt" when !statement.Node.Bool("is_procedure") => $"function {string.Join(".", statement.Node.Names("funcname"))}",
            "CreateTrigStmt" when statement.Node.Obj("relation") is { } relation => $"trigger {statement.Node.Str("trigname")} on {relation.Relation()}",
            _ => null,
        };

    private static string Cut(string text, int start, int end) => text.Remove(start, end - start);

    private static string Replace(string text, FuzzSpan span, string with) => text.Remove(span.Start, span.End - span.Start).Insert(span.Start, with);

    /// <summary>Removes the span and the white space before it.</summary>
    private static string CutWithSpaceBefore(string text, FuzzSpan span)
    {
        var start = span.Start;
        while (start > 0 && char.IsWhiteSpace(text[start - 1]))
        {
            start--;
        }

        return Cut(text, start, span.End);
    }

    /// <summary>Removes an element of a list with the comma that joins it to the next one, or the previous one for the last.</summary>
    private static string RemoveElement(string text, IReadOnlyList<FuzzSpan> elements, int index)
        => index < elements.Count - 1
            ? Cut(text, elements[index].Start, elements[index + 1].Start)
            : Cut(text, elements[index - 1].End, elements[index].End);

    /// <summary>What a project has that edits name: its statements, tables, indexes, views, functions, and the names it declares.</summary>
    private sealed class Inventory
    {
        public required IReadOnlyList<FuzzStatement> Statements { get; init; }

        public required IReadOnlyList<FuzzTable> Tables { get; init; }

        public required IReadOnlyList<FuzzStatement> Indexes { get; init; }

        public required IReadOnlyList<FuzzStatement> Views { get; init; }

        public required IReadOnlyList<FuzzStatement> Functions { get; init; }

        public required IReadOnlyList<string> Names { get; init; }

        /// <summary>The tables attached as partitions with <c>ALTER TABLE ... ATTACH PARTITION</c>, as <c>init</c> and <c>pg_dump</c> write them.</summary>
        public required IReadOnlySet<string> Partitions { get; init; }

        public static Inventory Of(FuzzProject project)
        {
            var statements = project.Files.SelectMany(file => FuzzStatement.Parse(file.Key, file.Value) ?? []).ToArray();
            var tables = statements.Select(FuzzTable.Read).OfType<FuzzTable>().ToArray();
            var indexes = statements.Where(static s => s.Kind == "IndexStmt" && s.Node.Str("idxname") is not null).ToArray();
            var views = statements.Where(static s => s.Kind == "ViewStmt" || (s.Kind == "CreateTableAsStmt" && s.Node.Str("objtype") == "OBJECT_MATVIEW")).ToArray();
            var functions = statements.Where(static s => s.Kind == "CreateFunctionStmt" && !s.Node.Bool("is_procedure")).ToArray();
            var names = tables.SelectMany(static t => t.Columns.Select(static c => c.Name).Append(t.Name.Split('.')[^1]))
                .Concat(indexes.Select(static s => s.Node.Str("idxname")!))
                .Concat(views.Select(static s => Key(s)!.Split(' ')[^1].Split('.')[^1]))
                .Where(static name => name.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray();
            var partitions = statements.Where(static s => s.Kind == "AlterTableStmt")
                .SelectMany(static s => s.Node.Arr("cmds"))
                .Select(static cmd => cmd.Unwrap().Node)
                .Where(static cmd => cmd.Str("subtype") == "AT_AttachPartition")
                .Select(static cmd => cmd.Obj("def")?.Obj("PartitionCmd")?.Obj("name")?.Relation())
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            return new Inventory { Statements = statements, Tables = tables, Indexes = indexes, Views = views, Functions = functions, Names = names, Partitions = partitions };
        }
    }
}

using System.Text;

namespace Hkmast.Semantics;

internal sealed class DeepTypeStructurePass
{
    /// <summary>
    /// Structure comes from <see cref="Hkmast.Parser.SqlSyntaxTree.Types"/>: one <c>TypeNode</c> per genuine <c>CREATE TYPE</c> statement
    /// (pg_query's AST, G-78), carrying its enum labels, its composite fields, and its range options as the parser read them (G-90 part 4).
    /// A composite field's type and a range option's value are the text as written (<c>integer</c>, not pg_query's internal
    /// <c>pg_catalog.int4</c>), since that is what is deployed. Before G-90, this pass cut the body out of the statement's text with a
    /// regular expression and split it on commas character by character, so a comment inside the body broke fields and labels apart.
    /// </summary>
    public DatabaseModel Execute(DatabaseModel model, IEnumerable<Hkmast.Parser.SqlSyntaxTree> syntaxTrees)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(syntaxTrees);

        var types = new Dictionary<string, TypeDefinition>(model.Types, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var diagnostics = new List<SemanticDiagnostic>(model.Diagnostics);

        foreach (var syntaxTree in syntaxTrees)
        {
            foreach (var typeNode in syntaxTree.Types)
            {
                // Stryker disable once string : the parser gives every CREATE TYPE its name
                var typeKey = DatabaseModel.CreateKey(typeNode.SchemaName, typeNode.Name ?? string.Empty);
                TypeDefinition? typeDefinition = null;
                if (typeNode.Form is null || !types.TryGetValue(typeKey, out typeDefinition))
                {
                    // A type with no form has no structure (a shell or base type is not a TypeNode since G-241), and every TypeNode was already declared by DeclarationPass.
                    continue;
                }

                var updatedType = typeNode.Form switch
                {
                    "composite" => MapCompositeType(typeDefinition, typeNode, diagnostics) with { IsComposite = true },
                    // Stryker disable once nullcoalescing : the parser gives every range its options, an empty list when it has none
                    "range" => WithComparableSubtype(MapRangeType(typeDefinition, typeNode.RangeOptions ?? []), typeNode.RangeSubtype),
                    "enum" => typeDefinition with { CompositeFields = [], RangeOptions = null, EnumLabels = typeNode.EnumLabels, EnumLabelRenames = typeNode.EnumLabelRenames, IsEnum = true },
                    "base" => MapBaseType(model, typeDefinition, typeNode, diagnostics),
                    _ => typeDefinition,
                };

                types[typeKey] = WithComparableFieldTypes(updatedType, typeNode.CompositeFieldTypes) with { HasTypedTables = typeNode.HasTypedTables };
            }

            foreach (var domainNode in syntaxTree.Domains)
            {
                // Stryker disable once string : the parser gives every CREATE DOMAIN its name
                var typeKey = DatabaseModel.CreateKey(domainNode.SchemaName, domainNode.Name ?? string.Empty);
                if (!types.TryGetValue(typeKey, out var typeDefinition))
                {
                    // Stryker disable once statement : DeclarationPass declares every domain, so its key is always found
                    continue;
                }

                types[typeKey] = MapDomainStructure(model, typeDefinition, domainNode);
            }
        }

        return model with
        {
            Types = types,
            Diagnostics = diagnostics,
        };
    }

    /// <summary>
    /// A domain's structure comes straight from <see cref="Hkmast.Parser.DomainNode"/>'s own AST-derived fields
    /// (G-77) - unlike composite/range/enum types above, there is no text re-parsing to do: pg_query's tree
    /// already gives the base type, DEFAULT, NOT NULL, and each CHECK constraint directly.
    /// </summary>
    private static TypeDefinition MapDomainStructure(DatabaseModel model, TypeDefinition typeDefinition, Hkmast.Parser.DomainNode domainNode)
    {
        var referencedTypes = new HashSet<string>(typeDefinition.ReferencedTypes, Hkmast.Parser.SqlIdentifiers.NameComparer);
        if (!string.IsNullOrWhiteSpace(domainNode.BaseType))
        {
            // The parser's name, already folded as PostgreSQL folds it: a quoted name keeps its case (G-286). NormalizeTypeReference reads
            // written text, with its quotes, and would lower-case a quoted name that reaches it without them.
            referencedTypes.Add(domainNode.BaseType.Trim());
        }

        // A domain's DEFAULT (unlike its CHECK constraints, needed below for the canonical comparison anyway) keeps
        // only raw text, not a tree, so a function call there does not become a dependency; DEFAULT is almost
        // always a literal, and getting this wrong for the rare function-valued default is a missed deploy-order
        // edge, not a wrong one.
        var referencedFunctions = new HashSet<string>(typeDefinition.ReferencedFunctions, Hkmast.Parser.SqlIdentifiers.NameComparer);

        var referencedOperators = new List<string>(typeDefinition.ReferencedOperators);
        var checkConstraints = new List<DomainCheckConstraintDefinition>();
        foreach (var check in domainNode.CheckConstraints)
        {
            var checkReferences = ExpressionAstReader.Collect(check.ExpressionAst);
            referencedOperators.AddRange(OperatorReferences.Resolve(model, checkReferences.OperatorUses, typeDefinition.SchemaName, OperandScope.ForDomain(typeDefinition)));
            foreach (var function in checkReferences.Functions)
            {
                referencedFunctions.Add(function);
            }

            checkConstraints.Add(new DomainCheckConstraintDefinition(check.Name, check.RawExpression) { ExpressionAst = check.ExpressionAst, IsNotValid = check.IsNotValid });
        }

        return typeDefinition with
        {
            DomainBaseType = domainNode.BaseType,
            DomainWrittenBaseType = domainNode.WrittenBaseType,
            DomainBaseTypeModifiers = domainNode.BaseTypeModifiers,
            DomainBaseTypeArrayDimensions = domainNode.BaseTypeArrayDimensions,
            DomainIntervalFields = domainNode.BaseTypeIntervalFields,
            DomainRawDefaultExpression = domainNode.RawDefaultExpression,
            DomainDefaultExpressionAst = domainNode.DefaultExpressionAst,
            DomainIsNotNull = domainNode.IsNotNull,
            DomainCollationName = domainNode.CollationName,
            // Stryker disable once nullcoalescing : the parser gives every domain its name, and the definition was made from this node
            DomainCheckConstraints = AssignCheckConstraintNames(domainNode.Name ?? typeDefinition.Name, checkConstraints),
            ReferencedTypes = referencedTypes.ToArray(),
            ReferencedFunctions = referencedFunctions.ToArray(),
            ReferencedOperators = OperatorReferences.Merge([], referencedOperators),
        };
    }

    /// <summary>
    /// A base type's options (G-267, the user's design of 2026-11-09, item 5) in their comparison form (<see cref="BaseTypeOptionsDefinition"/>): every option, PostgreSQL's
    /// default filled in for one not stated, a function named <c>schema.name</c>. An unqualified function is the project's of that name in the first schema of the
    /// search path that has one, as PostgreSQL resolves it when the statement runs; one the project does not declare is PostgreSQL's own (<c>pg_catalog</c>). One
    /// only in the type's own schema, off the path, is an error, since PostgreSQL does not find it (G-483). The functions
    /// are what the type is created after, and <c>ELEMENT</c> and <c>LIKE</c> the types. What is deployed is the statement as written.
    /// </summary>
    private static TypeDefinition MapBaseType(DatabaseModel model, TypeDefinition typeDefinition, Hkmast.Parser.TypeNode typeNode, ICollection<SemanticDiagnostic> diagnostics)
    {
        var functions = new Dictionary<string, string>(StringComparer.Ordinal);
        var writtenFunctions = new Dictionary<string, string>(StringComparer.Ordinal);
        var stated = new HashSet<string>(StringComparer.Ordinal);
        var referencedTypes = new HashSet<string>(typeDefinition.ReferencedTypes, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var options = new BaseTypeOptionsDefinition();

        foreach (var option in typeNode.BaseTypeOptions)
        {
            var name = option.Name.ToUpperInvariant();
            stated.Add(name);
            var parts = option.NameParts;
            var last = parts.Count > 0 ? parts[^1] : null;
            switch (name)
            {
                case var _ when BaseTypeOptionsDefinition.FunctionOptions.Contains(name) && parts.Count > 0:
                    functions[name] = ResolveBaseTypeFunction(model, typeDefinition.SchemaName, parts);
                    writtenFunctions[name] = string.Join('.', parts.Select(Hkmast.Parser.SqlIdentifiers.QuotePlain));
                    if (parts.Count == 1
                        && Hkmast.Parser.SqlIdentifiers.TrySplitLastKeyPart(functions[name], out var resolvedSchema, out _)
                        && !string.Equals(resolvedSchema, "pg_catalog", StringComparison.Ordinal)
                        && !model.SearchPathFor(typeDefinition.SchemaName).Contains(resolvedSchema, Hkmast.Parser.SqlIdentifiers.NameComparer))
                    {
                        var path = model.SearchPathFor(typeDefinition.SchemaName);
                        diagnostics.Add(SemanticDiagnostics.Error(
                            $"Type '{typeDefinition.Key}': {name} = {writtenFunctions[name]} names a function its search path ({(path.Count == 0 ? "empty" : string.Join(", ", path))}) does not find; {functions[name]} is not on it, and PostgreSQL looks an unqualified name up on the search path only, so it would refuse the statement. Qualify the name.",
                            typeDefinition.Location,
                            nameof(DeepTypeStructurePass)));
                    }
                    break;
                case "INTERNALLENGTH":
                    // Stryker disable once string : VARIABLE does not parse as a number either, so its length is -1 without this test too
                    options = options with
                    {
                        InternalLength = string.Equals(last, "variable", StringComparison.OrdinalIgnoreCase) ? -1
                            : int.TryParse(option.Value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var length) ? length : -1,
                    };
                    break;
                case "PASSEDBYVALUE":
                    options = options with { PassedByValue = ReadBoolean(option.Value) };
                    break;
                case "ALIGNMENT":
                    options = options with { Alignment = OptionWord(option) switch { "char" or "pg_catalog.bpchar" => "c", "int2" or "pg_catalog.int2" => "s", "double" or "float8" or "pg_catalog.float8" => "d", _ => "i" } };
                    break;
                case "STORAGE":
                    options = options with { Storage = OptionWord(option) switch { "external" => "e", "main" => "m", "extended" => "x", _ => "p" } };
                    break;
                case "LIKE" when parts.Count > 0:
                    options = options with { Like = ComparableBaseTypeReference(parts), WrittenLike = string.Join('.', parts.Select(Hkmast.Parser.SqlIdentifiers.QuotePlain)) };
                    referencedTypes.Add(NormalizeTypeReference(string.Join('.', parts)));
                    break;
                case "CATEGORY" when option.Value is { Length: > 0 }:
                    options = options with { Category = option.Value[..1] };
                    break;
                case "PREFERRED":
                    options = options with { Preferred = ReadBoolean(option.Value) };
                    break;
                case "DEFAULT":
                    options = options with { Default = option.Value };
                    break;
                case "ELEMENT" when parts.Count > 0:
                    options = options with { Element = ComparableBaseTypeReference(parts) };
                    referencedTypes.Add(NormalizeTypeReference(string.Join('.', parts)));
                    break;
                case "DELIMITER" when option.Value is { Length: > 0 }:
                    options = options with { Delimiter = option.Value[..1] };
                    break;
                case "COLLATABLE":
                    options = options with { Collatable = ReadBoolean(option.Value) };
                    break;
            }
        }

        // ELEMENT without SUBSCRIPT gets PostgreSQL's handler for a fixed-length array of the element (checked on 14 and 18).
        if (options.Element is not null && !functions.ContainsKey("SUBSCRIPT"))
        {
            functions["SUBSCRIPT"] = "pg_catalog.raw_array_subscript_handler";
        }

        // LIKE gives the four options it copies only where the definition does not state them; the server says what they are.
        if (options.Like is not null)
        {
            options = options with
            {
                InternalLength = stated.Contains("INTERNALLENGTH") ? options.InternalLength : null,
                PassedByValue = stated.Contains("PASSEDBYVALUE") ? options.PassedByValue : null,
                Alignment = stated.Contains("ALIGNMENT") ? options.Alignment : null,
                Storage = stated.Contains("STORAGE") ? options.Storage : null,
            };
        }

        var referencedFunctions = new HashSet<string>(typeDefinition.ReferencedFunctions, Hkmast.Parser.SqlIdentifiers.NameComparer);
        referencedFunctions.UnionWith(functions.Values.Where(static function => !function.StartsWith("pg_catalog.", StringComparison.Ordinal)));

        return typeDefinition with
        {
            BaseTypeOptions = options with { Functions = functions, WrittenFunctions = writtenFunctions, Stated = stated },
            BaseTypeWrittenText = typeNode.RawStatementSql.Trim().TrimEnd(';').TrimEnd(),
            ReferencedTypes = referencedTypes.Where(static type => !string.IsNullOrWhiteSpace(type)).ToArray(),
            ReferencedFunctions = referencedFunctions.ToArray(),
        };
    }

    /// <summary>
    /// A function a base type names, as <c>schema.name</c>: as written when qualified, else the project's in the first schema of the search path that has one (G-483),
    /// else the project's in the type's own schema (off the path, which <see cref="MapBaseType"/> reports), else PostgreSQL's. A name with a dot in it, from a quoted
    /// string (<c>'app.t_in'</c>), is one name, which no built-in function has, so one the project does not declare is a missing function on the path.
    /// </summary>
    internal static string ResolveBaseTypeFunction(DatabaseModel model, string? typeSchema, IReadOnlyList<string> parts)
    {
        if (parts.Count > 1)
        {
            return Hkmast.Parser.SqlIdentifiers.JoinKey(parts[^2], parts[^1]);
        }

        var name = parts[^1];
        var schemas = model.Functions.Values.Where(function => string.Equals(function.Name, name, StringComparison.Ordinal)).Select(static function => function.SchemaName).ToHashSet(StringComparer.Ordinal);
        var path = model.SearchPathFor(typeSchema);
        var schema = path.FirstOrDefault(schemas.Contains)
            ?? (typeSchema is not null && schemas.Contains(typeSchema) ? typeSchema : null)
            ?? (name.Contains('.', StringComparison.Ordinal) ? path.FirstOrDefault() ?? typeSchema : null)
            ?? "pg_catalog";
        return Hkmast.Parser.SqlIdentifiers.JoinKey(schema, name);
    }

    /// <summary>A type a base type names (<c>ELEMENT</c>, <c>LIKE</c>), by the signature a column's type is compared by, so <c>int4</c>, <c>integer</c>, and <c>pg_catalog.int4</c> are one.</summary>
    internal static string ComparableBaseTypeReference(IReadOnlyList<string> parts)
        => ColumnTypeNormalizer.BuildComparableTypeSignature(string.Join('.', parts), [], 0, intervalFields: null);

    /// <summary>A boolean option as PostgreSQL reads it: written without a value is true.</summary>
    /// <summary>
    /// The word an <c>ALIGNMENT</c> or <c>STORAGE</c> option is written with, lower case, as PostgreSQL's <c>CREATE TYPE</c> compares it (G-456): a name's parts joined
    /// (<c>char</c> is <c>pg_catalog.bpchar</c> in the tree, <c>smallint</c> <c>pg_catalog.int2</c>, <c>double precision</c> <c>pg_catalog.float8</c>), or the string
    /// written in quotes (<c>'char'</c>). PostgreSQL accepts only the spellings the callers list, and refuses any other.
    /// </summary>
    private static string? OptionWord(Hkmast.Parser.BaseTypeOptionNode option)
        => (option.NameParts.Count > 0 ? string.Join('.', option.NameParts) : option.Value)?.ToLowerInvariant();

    private static bool ReadBoolean(string? value)
        => value is null || value.ToLowerInvariant() is "true" or "t" or "on" or "yes" or "y" or "1";

    /// <summary>
    /// Gives every CHECK constraint declared without a name the default name PostgreSQL assigns (confirmed against
    /// a real server, G-77): <c>&lt;domain&gt;_check</c>, then <c>&lt;domain&gt;_check1</c>, <c>_check2</c>, ...,
    /// skipping any name an explicit constraint on the same domain already uses. Unlike table constraints
    /// (<see cref="Hkmast.Parser.ConstraintNameAssigner"/>), a domain's own CHECK constraints are only ever
    /// declared together in its one <c>CREATE DOMAIN</c> statement, so PostgreSQL's numbering depends only on
    /// order within this list - there is no cross-file ambiguity to resolve.
    /// </summary>
    private static IReadOnlyList<DomainCheckConstraintDefinition> AssignCheckConstraintNames(string domainName, IReadOnlyList<DomainCheckConstraintDefinition> checks)
    {
        // Stryker disable once block : with no checks the loops below give an empty list too
        if (checks.Count == 0)
        {
            return checks;
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var check in checks)
        {
            if (!string.IsNullOrWhiteSpace(check.Name))
            {
                used.Add(check.Name);
            }
        }

        var result = new List<DomainCheckConstraintDefinition>(checks.Count);
        var suffix = 0;
        foreach (var check in checks)
        {
            if (!string.IsNullOrWhiteSpace(check.Name))
            {
                result.Add(check);
                continue;
            }

            string candidate;
            do
            {
                candidate = suffix == 0 ? $"{domainName}_check" : $"{domainName}_check{suffix.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                suffix++;
            }
            while (!used.Add(candidate));

            result.Add(check with { Name = candidate, IsNameGenerated = true });
        }

        return result;
    }

    /// <summary>
    /// Gives each composite field the canonical type pg_query's parse of it yields (G-99). The field text stays as written for
    /// deployment; this is only what comparison uses.
    /// </summary>
    private static TypeDefinition WithComparableFieldTypes(TypeDefinition type, IReadOnlyList<Hkmast.Parser.CompositeFieldTypeNode> fieldTypes)
    {
        // Stryker disable once logical,block : the fields are made from the parser's field types (MapCompositeType), so either both lists are empty or neither is, apart from fields left out for an unread type, and mapping no field changes nothing
        if (fieldTypes.Count == 0 || type.CompositeFields.Count == 0)
        {
            return type;
        }

        var byName = new Dictionary<string, Hkmast.Parser.CompositeFieldTypeNode>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var fieldType in fieldTypes)
        {
            byName.TryAdd(fieldType.Name, fieldType);
        }

        return type with
        {
            CompositeFields = type.CompositeFields
                .Select(field =>
                    // Stryker disable once logical : every field is one of the parser's field types, so its name is always found
                    byName.TryGetValue(field.Name, out var fieldType) && fieldType.BaseType is not null
                    ? field with
                    {
                        ComparableType = ColumnTypeNormalizer.BuildComparableTypeSignature(fieldType.BaseType, fieldType.Modifiers, fieldType.ArrayDimensions, fieldType.IntervalFields),
                    }
                    : field)
                .ToArray(),
        };
    }

    private static TypeDefinition MapCompositeType(
        TypeDefinition typeDefinition,
        Hkmast.Parser.TypeNode typeNode,
        ICollection<SemanticDiagnostic> diagnostics)
    {
        var fields = new List<CompositeTypeFieldDefinition>();
        var referencedTypes = new HashSet<string>(typeDefinition.ReferencedTypes, Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var field in typeNode.CompositeFieldTypes)
        {
            if (string.IsNullOrWhiteSpace(field.RawType))
            {
                diagnostics.Add(SemanticDiagnostics.Warning(
                    $"Type '{typeDefinition.Key}' contains a composite field '{field.Name}' whose type could not be read.",
                    typeDefinition.Location,
                    nameof(DeepTypeStructurePass)));
                continue;
            }

            var normalizedType = NormalizeTypeReference(field.RawType);
            fields.Add(new CompositeTypeFieldDefinition(field.Name, normalizedType, field.RawType.Trim()) { CollationName = field.CollationName, ArrayDimensions = field.ArrayDimensions });

            if (!string.IsNullOrWhiteSpace(normalizedType))
            {
                referencedTypes.Add(normalizedType);
            }
        }

        return typeDefinition with
        {
            CompositeFields = fields,
            RangeOptions = null,
            EnumLabels = [],
            ReferencedTypes = referencedTypes.ToArray(),
        };
    }

    /// <summary>
    /// Gives a range's subtype the canonical type pg_query's parse of it yields (G-115), as a composite field gets (G-99). Without its type
    /// modifiers: <c>pg_range</c> keeps no modifier, so <c>subtype = numeric(10,2)</c> is created as a range over <c>numeric</c>.
    /// </summary>
    private static TypeDefinition WithComparableSubtype(TypeDefinition type, Hkmast.Parser.CompositeFieldTypeNode? subtype)
        => type.RangeOptions is { } options && subtype?.BaseType is not null
            ? type with
            {
                RangeOptions = options with
                {
                    ComparableSubtype = ColumnTypeNormalizer.BuildComparableTypeSignature(subtype.BaseType, [], subtype.ArrayDimensions, intervalFields: null),
                },
            }
            : type;

    private static TypeDefinition MapRangeType(TypeDefinition typeDefinition, IReadOnlyList<KeyValuePair<string, string>> options)
    {
        string? subtype = null;
        string? subtypeOperatorClass = null;
        string? multirangeTypeName = null;
        string? collationName = null;
        string? canonicalFunction = null;
        string? subtypeDiffFunction = null;

        var referencedTypes = new HashSet<string>(typeDefinition.ReferencedTypes, Hkmast.Parser.SqlIdentifiers.NameComparer);
        var referencedFunctions = new HashSet<string>(typeDefinition.ReferencedFunctions, Hkmast.Parser.SqlIdentifiers.NameComparer);

        foreach (var (key, value) in options)
        {
            // Stryker disable once logical : the parser reads an option only as a name, an equals sign, and a value, so neither is ever blank
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
            {
                // Stryker disable once statement : the parser reads an option only as a name, an equals sign, and a value, so neither is ever blank
                continue;
            }

            switch (key.ToUpperInvariant())
            {
                case "SUBTYPE":
                    subtype = NormalizeTypeReference(value);
                    if (!string.IsNullOrWhiteSpace(subtype))
                    {
                        referencedTypes.Add(subtype);
                    }

                    break;
                // An operator class, collation, or function is kept as written, quotes and all, since it is deployed as written: without its
                // quotes "C" was deployed as C, which PostgreSQL folds to c (G-115). The diff compares each as PostgreSQL reads it.
                case "SUBTYPE_OPCLASS":
                    subtypeOperatorClass = value.Trim();
                    break;
                case "COLLATION":
                    collationName = value.Trim();
                    break;
                case "CANONICAL":
                    canonicalFunction = value.Trim();
                    if (!string.IsNullOrWhiteSpace(canonicalFunction))
                    {
                        referencedFunctions.Add(NormalizeIdentifier(canonicalFunction));
                    }

                    break;
                case "MULTIRANGE_TYPE_NAME":
                    multirangeTypeName = value.Trim();
                    break;
                case "SUBTYPE_DIFF":
                    subtypeDiffFunction = value.Trim();
                    if (!string.IsNullOrWhiteSpace(subtypeDiffFunction))
                    {
                        referencedFunctions.Add(NormalizeIdentifier(subtypeDiffFunction));
                    }

                    break;
            }
        }

        return typeDefinition with
        {
            CompositeFields = [],
            RangeOptions = new RangeTypeOptionsDefinition(subtype, subtypeOperatorClass, collationName, canonicalFunction, subtypeDiffFunction) { MultirangeTypeName = multirangeTypeName },
            ReferencedTypes = referencedTypes.ToArray(),
            ReferencedFunctions = referencedFunctions.ToArray(),
        };
    }

    private static string NormalizeIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            // Stryker disable once string : the callers pass only a function name that is not blank
            return string.Empty;
        }

        // Stryker disable once bitwise : each part is trimmed below and a blank one left out, as these options do
        var parts = identifier
            .Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static part => NormalizeIdentifierPart(part))
            .Where(static part => !string.IsNullOrWhiteSpace(part));

        return string.Join('.', parts);
    }

    private static string NormalizeIdentifierPart(string part)
    {
        var trimmed = part.Trim();
        if (trimmed.Length >= 2 && trimmed[0] == '"' && trimmed[^1] == '"')
        {
            return trimmed[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
        }

        return trimmed;
    }

    private static string NormalizeTypeReference(string rawType)
    {
        if (string.IsNullOrWhiteSpace(rawType))
        {
            // Stryker disable once string : the callers pass only a type that is not blank
            return string.Empty;
        }

        var text = rawType.Trim();
        var builder = new StringBuilder(text.Length);
        var inDoubleQuote = false;
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (ch == '"')
            {
                if (inDoubleQuote && index + 1 < text.Length && text[index + 1] == '"')
                {
                    builder.Append('"');
                    index++;
                    continue;
                }

                inDoubleQuote = !inDoubleQuote;
                continue;
            }

            builder.Append(inDoubleQuote ? ch : char.ToLowerInvariant(ch));
        }

        return string.Join(' ', builder.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}

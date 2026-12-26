namespace Hkmast.Semantics;

/// <summary>
/// Which of the project's operators (G-129) an expression uses (G-138). A reader finds an operator by name (<c>===</c>, <c>OPERATOR(app.===)</c>), and a name
/// stands for the operators of that name the project defines in a schema the name can reach (the one it is qualified with, or a schema on the search path).
/// An operator the project does not define (every built-in) is not a reference.
/// <para>
/// Where the types of the operands are known (a cast, a typed or numeric literal, a column, a routine's parameter), the operator is matched by them, as
/// PostgreSQL resolves it (G-407): an operator that takes exactly those types is the one used, a built-in one too, so <c>$1::int8 &lt; $2::int8</c> is
/// the built-in <c>&lt;</c> and not a project <c>&lt;</c> on a domain over <c>int8</c>; otherwise every operator of the name that the operands could reach
/// is kept. An operand whose type is not known, or a form whose operands are not one value each (<c>IN</c>, <c>ANY</c>), keeps every operator of the name:
/// an extra dependency only fixes an order, while a missing one breaks it. Only where the operands certainly cannot reach an operator (a project type
/// on one side that no project cast converts to the other's) is it left out.
/// </para>
/// </summary>
internal static class OperatorReferences
{
    /// <summary>The pseudo-types an operator's operand can be declared with that take a value of more than one type.</summary>
    private static readonly HashSet<string> Polymorphic = new(StringComparer.Ordinal)
    {
        "any", "anyelement",
        // Stryker disable once string : a value PostgreSQL passes to an array pseudo-type is an array, which CouldReach keeps anyway (operandType ends in [])
        "anyarray",
        "anynonarray", "anyenum", "anyrange",
        // Stryker disable once string : a multirange is not one of the project's types (DeclarationPass declares only its range), so CouldReach keeps it anyway (no project type on either side)
        "anymultirange",
        "anycompatible",
        // Stryker disable once string : a value PostgreSQL passes to an array pseudo-type is an array, which CouldReach keeps anyway (operandType ends in [])
        "anycompatiblearray",
        "anycompatiblenonarray", "anycompatiblerange",
        // Stryker disable once string : a multirange is not one of the project's types (DeclarationPass declares only its range), so CouldReach keeps it anyway (no project type on either side)
        "anycompatiblemultirange",
        "record",
    };

    /// <summary>The operators named <paramref name="written"/>, every one of each name: what an operator's operands are is not known here.</summary>
    public static IReadOnlyList<string> Resolve(DatabaseModel model, IEnumerable<string> written, string? contextSchema = null)
    {
        // Stryker disable once statement : the class is internal and no caller passes null (written.Select would throw on it anyway)
        ArgumentNullException.ThrowIfNull(written);
        return Resolve(model, written.Select(OperatorUse.NameOnly), contextSchema, OperandScope.None);
    }

    /// <summary>The operators <paramref name="uses"/> use, matched by their operands' types where <paramref name="scope"/> and the uses make them known.</summary>
    public static IReadOnlyList<string> Resolve(DatabaseModel model, IEnumerable<OperatorUse> uses, string? contextSchema, OperandScope scope)
    {
        // Stryker disable once statement : the class is internal and no caller passes null (model.Operators would throw on it anyway)
        ArgumentNullException.ThrowIfNull(model);
        // Stryker disable once statement : the class is internal and no caller passes null
        ArgumentNullException.ThrowIfNull(uses);
        // Stryker disable once statement : the class is internal and no caller passes null
        ArgumentNullException.ThrowIfNull(scope);

        if (model.Operators.Count == 0)
        // Stryker disable once block : a shortcut only: with no operators no use finds a candidate, so the result is empty either way
        {
            return [];
        }

        var keys = new SortedSet<string>(Hkmast.Parser.SqlIdentifiers.NameComparer);
        foreach (var use in uses)
        {
            if (string.IsNullOrWhiteSpace(use.Name))
            // Stryker disable once block : as the statement inside it: the readers give every use a name, and an empty name would match no operator anyway
            {
                // Stryker disable once statement : the readers give every use a name (ReadNames has at least one part), and an empty name would match no operator anyway
                continue;
            }

            var (schema, operatorName) = OperatorNames.Split(use.Name.Trim());
            var candidates = model.Operators.Values
                .Where(candidate => string.Equals(candidate.OperatorName, operatorName, StringComparison.Ordinal)
                    && (schema is null
                        ? model.SearchPathFor(contextSchema).Contains(
                            candidate.SchemaName ??
                            // Stryker disable once string : the parser gives every operator a schema (DefaultSchema.Apply), so the fallback is never used
                            string.Empty,
                            Hkmast.Parser.SqlIdentifiers.NameComparer)
                        : string.Equals(candidate.SchemaName, schema, StringComparison.Ordinal)))
                .ToArray();
            if (candidates.Length == 0)
            // Stryker disable once block : a shortcut only: with no candidates the match below finds none either
            {
                // Stryker disable once statement : a shortcut only: with no candidates the match below finds none either
                continue;
            }

            var match = new TypedMatch(model, contextSchema, scope);
            if (schema is null)
            {
                // An operator in a later schema of the path is hidden by one with the same operand types in an earlier schema, as PostgreSQL hides it (G-482).
                candidates = match.Visible(candidates);
            }

            var matched = use.Typed ? match.Match(use, schema, operatorName, candidates) : candidates;
            foreach (var candidate in matched)
            {
                keys.Add(candidate.Key);
            }
        }

        return keys.ToArray();
    }

    /// <summary>The keys already on an object together with newly found ones, without repeats.</summary>
    public static IReadOnlyList<string> Merge(IReadOnlyList<string> existing, IEnumerable<string> found)
        => existing.Concat(found).Distinct(Hkmast.Parser.SqlIdentifiers.NameComparer).Order(Hkmast.Parser.SqlIdentifiers.NameComparer).ToArray();

    /// <summary>
    /// The matching of one use with known operand types, after PostgreSQL's operator type resolution (the manual's "Operators" under "Type Conversion"):
    /// an exact match first, then (a domain operand taken as its base type) an exact match on the base types, then whatever an operand could be converted to.
    /// </summary>
    private sealed class TypedMatch(DatabaseModel model, string? contextSchema, OperandScope scope)
    {
        public IReadOnlyList<OperatorDefinition> Match(OperatorUse use, string? schema, string operatorName, IReadOnlyList<OperatorDefinition> candidates)
        {
            // A prefix use (-x) is never a binary operator, nor a binary use a prefix one.
            var shaped = candidates.Where(candidate => (use.Left is null) == string.IsNullOrWhiteSpace(candidate.LeftType)
                && (use.Right is null) == string.IsNullOrWhiteSpace(candidate.RightType)).ToArray();
            if (shaped.Length == 0)
            // Stryker disable once block : a shortcut only: every list returned below is drawn from shaped, so with none shaped the result is empty either way
            {
                return [];
            }

            var left = use.Left is null ? null : Operand(use.Left);
            var right =
                // Stryker disable once conditional : PostgreSQL 14 removed postfix operators, so every operator expression pg_query reads has a right operand
                use.Right is null ? null : Operand(use.Right);
            if (
                // Stryker disable once logical : an operand of unknown type has no Type and is not untyped, so the check below returns the same list for it
                left is { Known: false } || right is { Known: false })
            // Stryker disable once block : an operand of unknown type has no Type and is not untyped, so the check below returns the same list for it
            {
                return shaped;
            }

            // An untyped string literal is taken as the other operand's type, for the exact match only; it can be converted to anything.
            var leftType =
                // Stryker disable once nullcoalescing : an untyped operand has no Type, so only one side of ?? can be non-null and their order does not matter (this also ignores the remove-right mutant, which AnUntypedLiteralOnTheLeftIsTakenAsTheRightOperandsType kills)
                left?.Type ?? (left is { IsUntyped: true } ? right?.Type : null);
            var rightType =
                // Stryker disable once nullcoalescing : an untyped operand has no Type, so only one side of ?? can be non-null and their order does not matter
                right?.Type ?? (
                    // Stryker disable once conditional : right is never null (no postfix operators) and an operand of unknown type returned above, so this runs only for an untyped literal
                    right is { IsUntyped: true } ? left?.Type : null);
            if (
                // Stryker disable once logical : with both operands known, a side has no type only when both are untyped literals or a prefix operand is one; matching on goes on to keep every shaped operator then too (no exact match, no built-in on none, CouldReach skipped for untyped)
                (left is not null && leftType is null) || (
                    // Stryker disable once equality : right is never null (no postfix operators), so right is null is always false and right is not null always true
                    right is not null && rightType is null))
            // Stryker disable once block : reached only for untyped literals with no other typed operand; matching on keeps every shaped operator then too (no exact match, no built-in on none, CouldReach skipped for untyped)
            {
                // Two untyped literals: nothing to match by.
                return shaped;
            }

            // The built-in operators are found only through pg_catalog, which an unqualified name always searches and OPERATOR(app.x) never does.
            var builtInVisible = schema is null || string.Equals(schema, "pg_catalog", StringComparison.Ordinal);

            var exact = shaped.Where(candidate => Same(leftType, candidate.LeftType, candidate) && Same(rightType, candidate.RightType, candidate)).ToArray();
            if (exact.Length > 0)
            {
                return exact;
            }

            if (builtInVisible && BuiltInOperators.Has(operatorName, leftType, rightType))
            {
                return [];
            }

            // A domain is taken as its base type from here on; an operator taking exactly the base types then wins over one reached by a conversion.
            var leftBase = leftType is null ? null : BaseOf(leftType);
            var rightBase =
                // Stryker disable once conditional : rightType is never null here: right is never null (no postfix operators) and an untyped right with no typed left returned above
                rightType is null ? null : BaseOf(rightType);
            if ((leftType is not null && leftBase is null) || (rightType is not null && rightBase is null))
            {
                // A domain whose base type is not known: nothing more can be told.
                return shaped;
            }

            if (!string.Equals(leftBase, leftType, StringComparison.Ordinal) || !string.Equals(rightBase, rightType, StringComparison.Ordinal))
            {
                var exactOnBase = shaped.Where(candidate => Same(leftBase, candidate.LeftType, candidate) && Same(rightBase, candidate.RightType, candidate)).ToArray();
                if (exactOnBase.Length > 0)
                {
                    return exactOnBase;
                }

                if (builtInVisible && BuiltInOperators.Has(operatorName, leftBase, rightBase))
                {
                    return [];
                }
            }

            return shaped.Where(candidate => (left is null || left.IsUntyped || CouldReach(leftType!, candidate.LeftType!, candidate))
                && (right is null || right.IsUntyped || CouldReach(rightType!, candidate.RightType!, candidate))).ToArray();
        }

        /// <summary>
        /// The candidates PostgreSQL can see under an unqualified name: an operator is hidden by one in a schema earlier on the search path that takes the same
        /// operand types.
        /// </summary>
        public OperatorDefinition[] Visible(OperatorDefinition[] candidates)
        {
            var path = model.SearchPathFor(contextSchema);
            int Rank(OperatorDefinition candidate)
            {
                for (var index = 0; index < path.Count; index++)
                {
                    if (Hkmast.Parser.SqlIdentifiers.NameComparer.Equals(path[index], candidate.SchemaName))
                    {
                        return index;
                    }
                }

                return int.MaxValue;
            }

            return candidates
                .Where(candidate => !candidates.Any(other => Rank(other) < Rank(candidate)
                    && string.Equals(Declared(other.LeftType, other), Declared(candidate.LeftType, candidate), StringComparison.Ordinal)
                    && string.Equals(Declared(other.RightType, other), Declared(candidate.RightType, candidate), StringComparison.Ordinal)))
                .ToArray();
        }

        private string? Declared(string? declared, OperatorDefinition candidate)
            => string.IsNullOrWhiteSpace(declared) ? null : Identity(Canonical(declared), candidate.SchemaName);

        private static string Canonical(string? declared) => RoutineTypeNames.CanonicalizeKeepingSchema(declared);

        private sealed record Typed(string? Type, bool IsUntyped)
        {
            public bool Known => Type is not null || IsUntyped;
        }

        private Typed Operand(OperatorOperand operand)
        {
            if (operand.IsUntypedLiteral)
            {
                return new Typed(null, true);
            }

            var type = scope.TypeOf(operand, model, contextSchema);
            return new Typed(type is null || type == "unknown" ? null : Identity(type, contextSchema), false);
        }

        /// <summary>An operand type is the operator's own operand type, both found as PostgreSQL finds them.</summary>
        private bool Same(string? operandType, string? declared, OperatorDefinition candidate)
            => string.IsNullOrWhiteSpace(declared)
                ? operandType is null
                : operandType is not null && string.Equals(operandType, Identity(Canonical(declared), candidate.SchemaName), StringComparison.Ordinal);

        /// <summary>
        /// Whether a value of <paramref name="operandType"/> could be passed to <paramref name="declared"/> without an explicit cast. Only a project type on one
        /// side, with no project cast between the two, is certainly not: a built-in type may have an implicit cast to another, and an array or a type the project
        /// does not define is not known well enough to say.
        /// </summary>
        private bool CouldReach(string operandType, string declared, OperatorDefinition candidate)
        {
            var target = Identity(Canonical(declared), candidate.SchemaName);
            if (string.Equals(operandType, target, StringComparison.Ordinal) || Polymorphic.Contains(target))
            {
                return true;
            }

            var operandBase = BaseOf(operandType);
            var targetBase = BaseOf(target);
            if (operandBase is null
                || targetBase is null
                || string.Equals(operandBase, targetBase, StringComparison.Ordinal)
                || operandType.EndsWith("[]", StringComparison.Ordinal)
                || target.EndsWith("[]", StringComparison.Ordinal))
            {
                return true;
            }

            if (ProjectType(operandBase) is null && ProjectType(targetBase) is null)
            {
                return true;
            }

            // A project cast may convert one to the other (the context it is used in does not matter here: keeping an edge is safe).
            var sources = new[] { operandType, operandBase };
            var targets = new[] { target, targetBase };
            return model.Casts.Values.Any(cast => sources.Contains(Identity(Canonical(cast.SourceType), null), StringComparer.Ordinal)
                && targets.Contains(Identity(Canonical(cast.TargetType), null), StringComparer.Ordinal));
        }

        /// <summary>A domain's base type, through a domain over a domain; any other type is its own. Null when a domain's base type is not known.</summary>
        private string? BaseOf(string type)
        {
            var current = type;
            for (var depth = 0; depth < 16; depth++)
            {
                if (ProjectType(current) is not { } definition || !string.Equals(definition.TypeKind, "domain", StringComparison.Ordinal))
                {
                    return current;
                }

                if (definition.DomainBaseType is not { Length: > 0 } baseType)
                {
                    return null;
                }

                var dimensions = definition.DomainBaseTypeArrayDimensions;
                var arrayMarks =
                    // Stryker disable once conditional,logical,equality : DeclarationPass keeps a domain's array bounds in DomainBaseTypeArrayDimensions, never in DomainBaseType, and repeating [] no times adds nothing, so always adding the marks, or adding them for dimensions >= 0, gives the same type (this also ignores the conditional-false and dimensions < 0 mutants, which ADomainOverAnArrayIsMatchedByTheArrayType kills)
                    dimensions > 0 && !baseType.EndsWith("[]", StringComparison.Ordinal) ? string.Concat(Enumerable.Repeat("[]", dimensions)) : string.Empty;
                current = Identity(Canonical(baseType + arrayMarks), definition.SchemaName);
            }

            return null;
        }

        private TypeDefinition? ProjectType(string identity)
            =>
                // Stryker disable once logical : the model holds no null type, so type is not null exactly when TryGetType finds one (this also ignores the mutant on the && before the TypeKind test, which AnOperatorOnAPseudoTypeTakesAProjectType kills)
                model.TryGetType(identity, out var type) && type is not null && !string.Equals(
                    type.TypeKind,
                    // Stryker disable once string : an extension is keyed extension:name, which no type name an operand or an operator is written with resolves to
                    "extension",
                    StringComparison.Ordinal) ? type : null;

        /// <summary>
        /// A type name as PostgreSQL finds it: a built-in name is the built-in type (pg_catalog comes first); an unqualified name the project defines along the
        /// search path is that type, as <c>schema.name</c>; anything else stays as it is.
        /// </summary>
        private string Identity(string canonical, string? schemaName)
        {
            var arrayMarks = string.Empty;
            var name = canonical;
            while (name.EndsWith("[]", StringComparison.Ordinal))
            {
                arrayMarks += "[]";
                name = name[..^2];
            }

            if (name.Contains('.', StringComparison.Ordinal))
            // Stryker disable once block : a qualified name finds no type along the path below (CreateKey quotes its dot as one name), so it is returned as it is either way
            {
                return (
                    // Stryker disable once logical : the model holds no null type, so qualified is not null exactly when TryGetType finds one
                    model.TryGetType(name, out var qualified) &&
                    // Stryker disable once equality : the model keys its types ordinally, so a type found under name has name as its key, and name is returned either way
                    qualified is not null ? qualified.Key : name) + arrayMarks;
            }

            if (BuiltInOperators.IsOperandType(name))
            {
                return name + arrayMarks;
            }

            foreach (var pathSchema in model.SearchPathFor(schemaName ?? contextSchema).Append("public"))
            {
                if (
                    // Stryker disable once logical : the model holds no null type, so type is not null exactly when TryGetType finds one
                    model.TryGetType(DatabaseModel.CreateKey(pathSchema, name), out var type) && type is not null)
                {
                    return type.Key + arrayMarks;
                }
            }

            return name + arrayMarks;
        }
    }
}

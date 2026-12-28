namespace Hkmast.Parser;

/// <summary>
/// A transient marker produced from a standalone <c>COMMENT ON ...</c> statement.
/// It carries no independent deploy identity; it is consumed by the semantic layer
/// to annotate an already-known table, column, view, routine, index, sequence, or
/// type definition with <see cref="CommentText"/>.
/// </summary>
public sealed record ObjectCommentNode(
    string ObjectKind,
    string? SchemaName,
    string? TableName,
    string? ColumnName,
    string? CommentText) : SqlNode("ObjectComment", TableName, SchemaName)
{
    /// <summary>
    /// For <c>ObjectKind == "Function"</c>, <c>"Procedure"</c>, <c>"Aggregate"</c>, or <c>"Routine"</c>, the comma-joined raw
    /// argument-type signature captured from the <c>COMMENT ON FUNCTION/PROCEDURE/AGGREGATE/ROUTINE name(types)</c>
    /// argument list, in the same format produced by <see cref="RoutineSignature.RenderArgumentTypeSignature"/>.
    /// Null for non-routine object kinds, and for an empty or missing argument list (<see cref="ArgumentsUnspecified"/> tells them apart).
    /// </summary>
    public string? ArgumentTypeSignature { get; init; }

    /// <summary>
    /// For a routine, true when the statement wrote no argument list (<c>COMMENT ON FUNCTION f</c>), which PostgreSQL resolves to the schema's one routine of
    /// that kind and name; false for <c>f()</c>, the routine with no arguments (G-427).
    /// </summary>
    public bool ArgumentsUnspecified { get; init; }

    /// <summary>
    /// For <c>ObjectKind == "Constraint"</c>, <c>"Trigger"</c>, or <c>"Policy"</c> (<c>COMMENT ON CONSTRAINT|TRIGGER|POLICY name ON table</c>), the name of the constraint, trigger, or policy;
    /// <c>TableName</c> is the table's (G-161, G-163).
    /// </summary>
    public string? ObjectName { get; init; }

    /// <summary>
    /// The kind as the statement words it, where one <see cref="ObjectKind"/> covers two (G-489): <c>TABLE</c> or <c>FOREIGN TABLE</c>, <c>VIEW</c> or <c>MATERIALIZED VIEW</c>,
    /// <c>TYPE</c> or <c>DOMAIN</c>; null for the others. PostgreSQL refuses a comment that names an object by another kind.
    /// </summary>
    public string? StatedKind { get; init; }
}


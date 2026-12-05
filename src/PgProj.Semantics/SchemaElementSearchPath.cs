using PgProj.Parser;

namespace PgProj.Semantics;

/// <summary>
/// The search path of an object written as an element of <c>CREATE SCHEMA s CREATE TABLE ... CREATE VIEW ...</c> (G-415). PostgreSQL creates each element with
/// <c>s</c> put first on the search path, ahead of the session's own (checked on PostgreSQL 14 to 18: <c>pg_catalog</c> is still searched first unless the
/// path names it), so a name the element writes without a schema is found in <c>s</c> before any other schema: a sequence in <c>nextval('q')</c>, a foreign
/// key's table, a view's table, a column's type, a function a <c>DEFAULT</c> or an index calls, a trigger's function. Such an object resolves its names along
/// <c>s</c> and then the path its schema would otherwise use (the project's <c>searchPath</c>, or a tenant's, G-290); every other object along the latter.
/// </summary>
public static class SchemaElementSearchPath
{
    private static readonly AsyncLocal<string?> s_resolving = new();

    /// <summary>The schema of the <c>CREATE SCHEMA</c> that made <paramref name="node"/> as one of its elements, or null.</summary>
    public static string? SchemaOf(ISemanticNode? node)
        => node switch
        {
            TableDefinition table => table.DeclarationNode?.SchemaElementOf,
            ColumnDefinition column => column.DeclarationNode?.SchemaElementOf,
            ConstraintDefinition constraint => constraint.DeclarationNode?.SchemaElementOf,
            IndexDefinition index => index.DeclarationNode?.SchemaElementOf,
            ViewDefinition view => view.DeclarationNode?.SchemaElementOf,
            TriggerDefinition trigger => trigger.DeclarationNode?.SchemaElementOf,
            SequenceDefinition sequence => sequence.DeclarationNode?.SchemaElementOf,
            _ => null,
        };

    /// <summary><paramref name="schema"/> first, then <paramref name="path"/> without it, as PostgreSQL puts the schema being created ahead of the session's path.</summary>
    public static IReadOnlyList<string> Prepend(string schema, IReadOnlyList<string> path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);
        ArgumentNullException.ThrowIfNull(path);
        return [schema, .. path.Where(entry => !SqlIdentifiers.NameComparer.Equals(entry, schema))];
    }

    /// <summary>The search path the names <paramref name="owner"/> writes are resolved along: an element's schema first (G-415), then its schema's path.</summary>
    public static IReadOnlyList<string> SearchPathFor(this DatabaseModel model, ISemanticNode owner)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(owner);
        return SchemaOf(owner) is { } element ? Prepend(element, model.OwnSearchPathFor(element)) : model.SearchPathFor(owner.SchemaName);
    }

    /// <summary>The search path the names <paramref name="node"/> writes are resolved along: an element's schema first (G-415), then its schema's path.</summary>
    public static IReadOnlyList<string> SearchPathFor(this DatabaseModel model, SqlNode node)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(node);
        return node.SchemaElementOf is { } element ? Prepend(element, model.OwnSearchPathFor(element)) : model.SearchPathFor(node.SchemaName);
    }

    /// <summary>
    /// While the names <paramref name="owner"/> writes are resolved, until the result is disposed: when it is an element of <c>CREATE SCHEMA s</c>, a lookup
    /// along the path of an object in <c>s</c> (<see cref="DatabaseModel.SearchPathFor(string?)"/>) finds <c>s</c> first, so the helpers a pass calls with the
    /// owner's schema resolve as PostgreSQL does. Otherwise, and for an object of another schema, nothing changes. Scoped to the calling flow (an
    /// <see cref="AsyncLocal{T}"/>), so builds running side by side do not see each other's.
    /// </summary>
    public static IDisposable ResolvingNamesOf(ISemanticNode? owner) => Enter(SchemaOf(owner));

    /// <inheritdoc cref="ResolvingNamesOf(ISemanticNode?)"/>
    public static IDisposable ResolvingNamesOf(SqlNode? node) => Enter(node?.SchemaElementOf);

    /// <summary>The schema whose elements' names are being resolved (<see cref="ResolvingNamesOf(ISemanticNode?)"/>), or null.</summary>
    internal static string? Current => s_resolving.Value;

    private static Scope Enter(string? schema)
    {
        var previous = s_resolving.Value;
        s_resolving.Value = schema;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                s_resolving.Value = previous;
            }
        }
    }
}

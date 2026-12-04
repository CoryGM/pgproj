namespace PgProj.Core;

/// <summary>
/// The renderings that gave up because a lock was not granted within the lock timeout (G-358), so the objects they were for are compared without the server's
/// rendering, and can read as changed when they are not. The run warns about them, and a table that timed out once is not waited for again in the same run.
/// </summary>
public sealed class RenderingLockWaits
{
    private readonly List<string> _objects = [];
    private readonly HashSet<string> _tables = new(StringComparer.Ordinal);

    /// <summary>What was left without a rendering, in the order it happened, each named with its schema: <c>trigger "t" on "public"."meet"</c>.</summary>
    public IReadOnlyList<string> Objects => _objects;

    /// <summary>True when a rendering on <paramref name="table"/> (<c>"schema"."name"</c>, quoted as the renderers quote it) already timed out in this run.</summary>
    public bool HasTimedOut(string table) => _tables.Contains(table);

    /// <summary>True when <paramref name="subject"/> was left without a rendering because of a lock.</summary>
    public bool Contains(string subject) => _objects.Contains(subject, StringComparer.Ordinal);

    /// <summary>Records <paramref name="subject"/>, and the table whose lock it waited for when the renderer knows it.</summary>
    public void Add(string subject, string? table)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        if (!_objects.Contains(subject, StringComparer.Ordinal))
        {
            _objects.Add(subject);
        }

        if (table is not null)
        {
            _tables.Add(table);
        }
    }
}

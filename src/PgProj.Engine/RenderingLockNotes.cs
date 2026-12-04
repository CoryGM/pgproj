namespace PgProj.Engine;

/// <summary>
/// What a run says about the objects it compared without the server's rendering because a lock was not granted within the rendering's lock timeout (G-358):
/// they can read as changed when they are not, so the person running it is told which, and why.
/// </summary>
internal static class RenderingLockNotes
{
    /// <summary>The warning for <paramref name="objects"/>, with the wait that ran out (<paramref name="lockTimeout"/>).</summary>
    public static string Describe(IReadOnlyList<string> objects, string lockTimeout)
        => $"Compared without the server's rendering, because another session held a lock for longer than {lockTimeout} (--lock-timeout sets the wait): "
            + $"{string.Join("; ", objects)}. {(objects.Count == 1 ? "It" : "They")} can read as changed when {(objects.Count == 1 ? "it is" : "they are")} not; "
            + "compare again when the tables are free, or with a longer --lock-timeout.";
}

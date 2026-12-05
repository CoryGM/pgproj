namespace PgProj.Core;

/// <summary>
/// The source database changed while it was read (G-413): a definition committed to the catalogs the read describes (an object created, altered, or dropped) between
/// the moment its snapshot was taken and the end of the read. The functions that print a definition read the catalog as it is now, so what was read can mix two
/// states, or the read failed with a server error the change explains. Nothing is compared, written, or changed; run it again.
/// </summary>
public sealed class SourceChangedException : Exception
{
    public SourceChangedException(IReadOnlyList<string> changedCatalogs, Exception? innerException)
        : base(Describe(), innerException)
    {
        ChangedCatalogs = changedCatalogs ?? throw new ArgumentNullException(nameof(changedCatalogs));
    }

    /// <summary>The catalogs (<c>pg_class</c>, <c>pg_trigger</c>, ...) whose rows differ from the state the read began with.</summary>
    public IReadOnlyList<string> ChangedCatalogs { get; }

    /// <summary>The message a shell shows.</summary>
    public static string Describe() => "the source database changed while it was read, so what was read could mix two states of it. Run it again.";
}

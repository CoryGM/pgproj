namespace PgProj.Parser;

/// <summary>
/// A <c>CREATE COLLATION name (PROVIDER = ..., LOCALE = ..., ...)</c> statement (G-148): a named way of ordering and comparing text, in a schema. Both forms are read:
/// the one with options, and <c>CREATE COLLATION name FROM other</c> (G-397), which copies another collation's attributes and keeps only <see cref="FromName"/>. <c>VERSION</c> is not read: it is the
/// version of the collation library the object was made against, which the server records itself and a project would never state.
/// </summary>
public sealed record CollationNode(string? Name, string? SchemaName) : SqlNode("Collation", Name, SchemaName)
{
    /// <summary>
    /// The collation a <c>FROM</c> copy is made from, its name parts joined with dots, or null for a collation made with options (G-397). The options are then empty:
    /// the settings are the source's, which the semantic model resolves from the project's own collations, or the server does for a built-in one.
    /// </summary>
    public string? FromName { get; init; }

    /// <summary>The provider in lower case: <c>libc</c> (PostgreSQL's default when none is written), <c>icu</c>, or <c>builtin</c> (PostgreSQL 17 and later).</summary>
    public string Provider { get; init; } = "libc";

    /// <summary>The locale of an <c>icu</c> or <c>builtin</c> collation (<c>LOCALE</c>, or <c>LC_COLLATE</c> when that is all that is written); null for <c>libc</c>.</summary>
    public string? Locale { get; init; }

    /// <summary>A <c>libc</c> collation's <c>LC_COLLATE</c> (the one <c>LOCALE</c> sets for both when it is written); null for the other providers.</summary>
    public string? LcCollate { get; init; }

    /// <summary>A <c>libc</c> collation's <c>LC_CTYPE</c>; null for the other providers.</summary>
    public string? LcCtype { get; init; }

    /// <summary>False for <c>DETERMINISTIC = false</c>, a collation that treats differently-encoded strings as equal; true otherwise.</summary>
    public bool IsDeterministic { get; init; } = true;

    /// <summary>An <c>icu</c> collation's tailoring rules (<c>RULES</c>, PostgreSQL 16 and later); null when there are none.</summary>
    public string? Rules { get; init; }
}

using PgProj.Diff;
using PgProj.Semantics;

namespace PgProj.Deploy;

/// <summary>
/// Emits <c>ALTER SEQUENCE ... OWNED BY table.column</c> for a sequence that was just created (G-58).
/// <c>OWNED BY</c> needs the table to exist, but the table's <c>DEFAULT nextval(...)</c> needs the sequence to exist
/// first, so a sequence is created without ownership and handed to its column after every table has been created.
/// Like <see cref="SchemaCreateOperation"/>, this is synthesized rather than derived from a change of its own.
/// </summary>
public sealed record class SequenceOwnershipOperation : SqlOperation
{
    public required SequenceDefinition Sequence { get; init; }

    public override string GenerateSql()
    {
        // The owner is the table as a key writes it, a name with a dot in it quoted there (G-376).
        var ownerParts = PgProj.Parser.SqlIdentifiers.SplitKey(Sequence.OwnedByTable);
        // Stryker disable once conditional,string : the generator makes this operation only for a sequence that names its table and column, so the table is never missing
        var ownerName = ownerParts.Count == 0 ? Quote(string.Empty) : string.Join('.', ownerParts.Select(Quote));

        // Stryker disable once string : the generator makes this operation only for a sequence that names its table and column, so the column is never missing
        return $"ALTER SEQUENCE {QualifiedName(Sequence)} OWNED BY {ownerName}.{Quote(Sequence.OwnedByColumn ?? string.Empty)};";
    }

    private static string QualifiedName(SequenceDefinition sequence)
        => string.IsNullOrWhiteSpace(sequence.SchemaName)
            ? Quote(sequence.Name)
            : $"{Quote(sequence.SchemaName)}.{Quote(sequence.Name)}";

    private static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}

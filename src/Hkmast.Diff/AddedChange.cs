using Hkmast.Semantics;

namespace Hkmast.Diff;

public sealed record class AddedChange : ChangeRecord
{
    public required ISemanticNode Node { get; init; }
}

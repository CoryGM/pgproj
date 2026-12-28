using Hkmast.Semantics;

namespace Hkmast.Diff;

public sealed record class RemovedChange : ChangeRecord
{
    public required ISemanticNode Node { get; init; }
}

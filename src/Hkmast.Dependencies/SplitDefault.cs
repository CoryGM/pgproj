namespace Hkmast.Dependencies;

/// <summary>A column whose default is set after the function it calls is created (G-484).</summary>
public sealed record SplitDefault(string Column, string FunctionId);

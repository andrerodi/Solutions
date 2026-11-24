namespace AndRod.Solutions.Infrastructure.S7Plus.Values;

/// <summary>What a node of the resolved variable tree is.</summary>
internal enum S7PlusNodeKind
{
    /// <summary>A readable tag, including arrays of primitives.</summary>
    Leaf,

    /// <summary>A structure; its children are the fields.</summary>
    Structure,

    /// <summary>An array of structures; its children are the elements, in index order.</summary>
    ArrayOfStructures,
}

/// <summary>A node of a selected PLC variable, resolved down to its readable leaves.</summary>
/// <param name="Name">The field name, or for an array element the driver's name such as <c>Steps[0]</c>.</param>
/// <param name="SymbolPath">The full symbol path used to read the node when it is a leaf.</param>
internal sealed record S7PlusNode(
    string Name,
    string SymbolPath,
    S7PlusNodeKind Kind,
    IReadOnlyList<S7PlusNode> Children
)
{
    /// <summary>The symbol paths of the leaves at and below this node, depth first, in child order.</summary>
    public IEnumerable<string> LeafPaths() =>
        Kind == S7PlusNodeKind.Leaf ? [SymbolPath] : Children.SelectMany(child => child.LeafPaths());
}

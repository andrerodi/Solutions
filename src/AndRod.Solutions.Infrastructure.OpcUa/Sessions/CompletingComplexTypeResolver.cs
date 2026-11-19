using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// Passes everything through to <paramref name="inner"/>, but completes structure definitions that a server left
/// incomplete, so the <see cref="ComplexTypeSystem"/> can load their types.
/// </summary>
/// <remarks>
/// <para>
/// The <see cref="ComplexTypeSystem"/> skips a structure whose <see cref="StructureDefinition.BaseDataType"/> or
/// <see cref="StructureDefinition.DefaultEncodingId"/> is null ("no DataTypeDefinition is available"), and its values
/// then stay undecoded. Some servers leave both empty, e.g. OPC PLC for the types of a NodeSet2 file it loads: the
/// NodeSet2 format has no attribute for the encoding, and its OPC UA stack does not derive it.
/// </para>
/// <para>
/// Both are found in the address space instead: the base type is the supertype of the data type, the encoding is
/// its <c>Default Binary</c> encoding node. A definition the server filled in is passed through unchanged.
/// </para>
/// </remarks>
internal sealed class CompletingComplexTypeResolver(IComplexTypeResolver inner)
    : IComplexTypeResolver,
        IDisposable
{
    private static readonly string[] BinaryEncoding = [BrowseNames.DefaultBinary];

    private readonly IComplexTypeResolver _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public NamespaceTable NamespaceUris => _inner.NamespaceUris;

    public IEncodeableFactoryBuilder FactoryBuilder => _inner.FactoryBuilder;

    public NodeIdDictionary<DataDictionary> DataTypeSystem => _inner.DataTypeSystem;

    public Task<IReadOnlyDictionary<NodeId, DataDictionary>> LoadDataTypeSystem(
        NodeId dataTypeSystem = default,
        CancellationToken ct = default
    ) => _inner.LoadDataTypeSystem(dataTypeSystem, ct);

    public async Task<(
        ExpandedNodeId typeId,
        ExpandedNodeId encodingId,
        DataTypeNode? dataTypeNode
    )> BrowseTypeIdsForDictionaryComponentAsync(ExpandedNodeId nodeId, CancellationToken ct = default)
    {
        (ExpandedNodeId typeId, ExpandedNodeId encodingId, DataTypeNode? dataTypeNode) =
            await _inner.BrowseTypeIdsForDictionaryComponentAsync(nodeId, ct);

        if (dataTypeNode is not null)
        {
            await CompleteAsync(dataTypeNode, ct);
        }

        return (typeId, encodingId, dataTypeNode);
    }

    public Task<ArrayOf<NodeId>> BrowseForEncodingsAsync(
        ArrayOf<ExpandedNodeId> nodeIds,
        string[] supportedEncodings,
        CancellationToken ct = default
    ) => _inner.BrowseForEncodingsAsync(nodeIds, supportedEncodings, ct);

    public Task<(
        ArrayOf<NodeId> encodings,
        ExpandedNodeId binaryEncodingId,
        ExpandedNodeId xmlEncodingId
    )> BrowseForEncodingsAsync(
        ExpandedNodeId nodeId,
        string[] supportedEncodings,
        CancellationToken ct = default
    ) => _inner.BrowseForEncodingsAsync(nodeId, supportedEncodings, ct);

    public async Task<ArrayOf<INode>> LoadDataTypesAsync(
        ExpandedNodeId dataType,
        bool nestedSubTypes = false,
        bool addRootNode = false,
        bool filterUATypes = true,
        CancellationToken ct = default
    )
    {
        ArrayOf<INode> nodes = await _inner.LoadDataTypesAsync(
            dataType,
            nestedSubTypes,
            addRootNode,
            filterUATypes,
            ct
        );

        foreach (INode node in nodes.ToArray() ?? [])
        {
            if (node is DataTypeNode dataTypeNode)
            {
                await CompleteAsync(dataTypeNode, ct);
            }
        }

        return nodes;
    }

    public async Task<INode?> FindAsync(ExpandedNodeId nodeId, CancellationToken ct = default)
    {
        INode? node = await _inner.FindAsync(nodeId, ct);

        if (node is DataTypeNode dataTypeNode)
        {
            await CompleteAsync(dataTypeNode, ct);
        }

        return node;
    }

    public Task<Variant> GetEnumTypeArrayAsync(ExpandedNodeId nodeId, CancellationToken ct = default) =>
        _inner.GetEnumTypeArrayAsync(nodeId, ct);

    public Task<NodeId> FindSuperTypeAsync(NodeId typeId, CancellationToken ct = default) =>
        _inner.FindSuperTypeAsync(typeId, ct);

    public void Dispose()
    {
        (_inner as IDisposable)?.Dispose();
    }

    /// <summary>
    /// Fills in the base type and default encoding of <paramref name="node"/>'s structure definition, if missing.
    /// </summary>
    /// <remarks>
    /// Replaces the definition on the node, which the inner resolver may cache: the next lookup then finds it
    /// complete and skips the browsing.
    /// </remarks>
    private async Task CompleteAsync(DataTypeNode node, CancellationToken ct)
    {
        if (
            !node.DataTypeDefinition.TryGetValue(out StructureDefinition? definition)
            || definition is null
            || (!definition.BaseDataType.IsNull && !definition.DefaultEncodingId.IsNull)
        )
        {
            return;
        }

        NodeId dataTypeId = ExpandedNodeId.ToNodeId(node.NodeId, NamespaceUris);

        if (dataTypeId.IsNull)
        {
            return;
        }

        StructureDefinition completed = (StructureDefinition)definition.Clone();

        if (completed.BaseDataType.IsNull)
        {
            completed.BaseDataType = await _inner.FindSuperTypeAsync(dataTypeId, ct);
        }

        if (completed.DefaultEncodingId.IsNull)
        {
            (_, ExpandedNodeId binaryEncodingId, _) = await _inner.BrowseForEncodingsAsync(
                node.NodeId,
                BinaryEncoding,
                ct
            );
            completed.DefaultEncodingId = ExpandedNodeId.ToNodeId(binaryEncodingId, NamespaceUris);
        }

        node.DataTypeDefinition = new ExtensionObject(completed, copy: false);
    }
}

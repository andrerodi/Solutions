using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// Browses the whole address space of an OPC UA server below <c>Objects</c>, so a user can select the nodes a data
/// source reads.
/// </summary>
/// <remarks>
/// <para>
/// Follows all hierarchical references (Organizes, HasComponent, HasProperty, ...) from objects and from variables:
/// servers such as Siemens S7-1500 expose the members of a structure (a UDT or struct in a data block) as child
/// variables of the structure's variable, and each of them can be selected by its own node id. Fields that only
/// exist inside a structured value, without a node of their own, are not returned.
/// </para>
/// <para>
/// Browses level by level, each level with as few requests as the server's operation limits and continuation
/// points allow (S7 servers allow only a few continuation points per session).
/// </para>
/// </remarks>
internal static class OpcUaAddressSpaceBrowser
{
    /// <summary>Nodes beyond this are left out and the result is marked truncated.</summary>
    internal const int MAX_NODES = 200_000;

    /// <summary>How many levels below <c>Objects</c> are followed; guards against endless hierarchies.</summary>
    internal const int MAX_DEPTH = 64;

    /// <summary>Attributes read per variable, in this order.</summary>
    private static readonly uint[] VariableAttributes =
    [
        Attributes.DataType,
        Attributes.ValueRank,
        Attributes.UserAccessLevel,
    ];

    public static async Task<DataSourceBrowseResult> BrowseAsync(
        ManagedSession session,
        ILogger logger,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(logger);

        BrowsedNode root = new(ObjectIds.ObjectsFolder, string.Empty, NodeClass.Object);
        List<BrowsedNode> variables = [];
        // A node reachable on several paths (or in a cycle of Organizes references) is returned once, where it
        // is found first, i.e. on its shortest path.
        HashSet<NodeId> visited = [root.NodeId];
        List<BrowsedNode> level = [root];
        int count = 0;
        bool truncated = false;

        for (int depth = 0; level.Count > 0 && !truncated; depth++)
        {
            if (depth == MAX_DEPTH)
            {
                logger.LogWarning(
                    "OPC UA address space is deeper than {MaxDepth} levels; the deeper nodes are left out.",
                    MAX_DEPTH
                );
                truncated = true;
                break;
            }

            (ArrayOf<ArrayOf<ReferenceDescription>> references, ArrayOf<ServiceResult> errors) =
                await session.ManagedBrowseAsync(
                    null,
                    null,
                    [.. level.Select(node => node.NodeId)],
                    0,
                    BrowseDirection.Forward,
                    ReferenceTypeIds.HierarchicalReferences,
                    true,
                    (uint)(NodeClass.Object | NodeClass.Variable),
                    cancellationToken
                );

            List<BrowsedNode> next = [];

            for (int i = 0; i < level.Count && !truncated; i++)
            {
                BrowsedNode parent = level[i];

                if (i < errors.Count && ServiceResult.IsBad(errors[i]))
                {
                    // One node that cannot be browsed (e.g. no access) must not hide the rest of the server.
                    logger.LogWarning(
                        "Could not browse OPC UA node {NodeId}: {Error}",
                        parent.NodeId,
                        errors[i]
                    );
                    continue;
                }

                if (i >= references.Count)
                {
                    continue;
                }

                foreach (ReferenceDescription reference in references[i])
                {
                    NodeId childId = ExpandedNodeId.ToNodeId(reference.NodeId, session.NamespaceUris);

                    // On another server, or already returned on another path.
                    if (childId.IsNull || !visited.Add(childId))
                    {
                        continue;
                    }

                    if (count == MAX_NODES)
                    {
                        logger.LogWarning(
                            "OPC UA address space has more than {MaxNodes} nodes; the rest are left out.",
                            MAX_NODES
                        );
                        truncated = true;
                        break;
                    }

                    BrowsedNode child = new(childId, NameOf(reference), reference.NodeClass);
                    parent.Children.Add(child);
                    next.Add(child);
                    count++;

                    if (child.NodeClass == NodeClass.Variable)
                    {
                        variables.Add(child);
                    }
                }
            }

            level = next;
        }

        await ReadVariableAttributesAsync(session, variables, cancellationToken);

        return new DataSourceBrowseResult(
            [.. root.Children.Select(node => node.ToDataSourceNode(session.NamespaceUris))],
            truncated
        );
    }

    /// <summary>The display name, else the browse name.</summary>
    private static string NameOf(ReferenceDescription reference)
    {
        string? displayName = reference.DisplayName.Text;

        return string.IsNullOrEmpty(displayName) ? reference.BrowseName.Name ?? string.Empty : displayName;
    }

    /// <summary>Reads the data type and access level of each variable, and the names of the data types.</summary>
    private static async Task ReadVariableAttributesAsync(
        ManagedSession session,
        IReadOnlyList<BrowsedNode> variables,
        CancellationToken cancellationToken
    )
    {
        if (variables.Count == 0)
        {
            return;
        }

        IReadOnlyList<DataValue> results = await session.ReadInChunksAsync(
            [
                .. variables.SelectMany(variable =>
                    VariableAttributes.Select(attribute => new ReadValueId
                    {
                        NodeId = variable.NodeId,
                        AttributeId = attribute,
                    })
                ),
            ],
            TimestampsToReturn.Neither,
            cancellationToken
        );

        for (int i = 0; i < variables.Count; i++)
        {
            BrowsedNode variable = variables[i];
            int offset = i * VariableAttributes.Length;

            variable.DataTypeId = ValueOf(results[offset]) is NodeId dataTypeId ? dataTypeId : NodeId.Null;
            variable.IsArray = ValueOf(results[offset + 1]) is int valueRank && valueRank >= ValueRanks.OneOrMoreDimensions;
            // Without a readable access level, let the user try: the read reports a bad value if not allowed.
            variable.IsReadable =
                ValueOf(results[offset + 2]) is not byte accessLevel
                || (accessLevel & AccessLevels.CurrentRead) != 0;
        }

        NodeId[] dataTypeIds = [.. variables.Select(v => v.DataTypeId).Where(id => !id.IsNull).Distinct()];
        Dictionary<NodeId, string> dataTypeNames = await ReadDataTypeNamesAsync(
            session,
            dataTypeIds,
            cancellationToken
        );

        foreach (BrowsedNode variable in variables)
        {
            if (dataTypeNames.TryGetValue(variable.DataTypeId, out string? name))
            {
                variable.DataType = variable.IsArray ? $"{name}[]" : name;
            }
        }
    }

    private static async Task<Dictionary<NodeId, string>> ReadDataTypeNamesAsync(
        ManagedSession session,
        NodeId[] dataTypeIds,
        CancellationToken cancellationToken
    )
    {
        Dictionary<NodeId, string> names = [];

        if (dataTypeIds.Length == 0)
        {
            return names;
        }

        IReadOnlyList<DataValue> results = await session.ReadInChunksAsync(
            [
                .. dataTypeIds.Select(id => new ReadValueId
                {
                    NodeId = id,
                    AttributeId = Attributes.DisplayName,
                }),
            ],
            TimestampsToReturn.Neither,
            cancellationToken
        );

        for (int i = 0; i < dataTypeIds.Length; i++)
        {
            names[dataTypeIds[i]] = ValueOf(results[i]) is LocalizedText { Text: { Length: > 0 } text }
                ? text
                // Unknown to the server (or no access): its id is still better than nothing.
                : dataTypeIds[i].ToString();
        }

        return names;
    }

    /// <summary>The value of a good read, else <c>null</c>.</summary>
    private static object? ValueOf(DataValue value)
    {
        return StatusCode.IsGood(value.StatusCode)
            ? value.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy)
            : null;
    }

    /// <summary>
    /// The path of a node, with the namespace URI instead of its index (<c>nsu=</c>), so it stays valid when the
    /// server's namespace table changes; nodes of the standard namespace keep <c>i=...</c>.
    /// </summary>
    internal static string PathOf(NodeId nodeId, NamespaceTable namespaceUris)
    {
        if (nodeId.NamespaceIndex == 0)
        {
            return nodeId.ToString();
        }

        string? uri = namespaceUris.GetString(nodeId.NamespaceIndex);

        return uri is null
            ? nodeId.ToString()
            : new ExpandedNodeId(nodeId, uri).ToString();
    }

    /// <summary>A node found while browsing, before it is turned into a <see cref="DataSourceNode"/>.</summary>
    private sealed class BrowsedNode(NodeId nodeId, string name, NodeClass nodeClass)
    {
        public NodeId NodeId { get; } = nodeId;
        public string Name { get; } = name;
        public NodeClass NodeClass { get; } = nodeClass;
        public List<BrowsedNode> Children { get; } = [];

        public NodeId DataTypeId { get; set; } = NodeId.Null;
        public bool IsArray { get; set; }
        public bool IsReadable { get; set; } = true;
        public string? DataType { get; set; }

        /// <summary>Converts the node and, recursively, its children.</summary>
        /// <remarks>Recursion is bounded by <see cref="MAX_DEPTH"/>.</remarks>
        public DataSourceNode ToDataSourceNode(NamespaceTable namespaceUris)
        {
            bool isVariable = NodeClass == NodeClass.Variable;

            return new DataSourceNode(
                PathOf(NodeId, namespaceUris),
                Name,
                isVariable ? DataSourceNodeKind.Variable : DataSourceNodeKind.Object,
                DataType,
                IsSelectable: !isVariable || IsReadable,
                [.. Children.Select(child => child.ToDataSourceNode(namespaceUris))]
            );
        }
    }
}

using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Microsoft.Extensions.Logging;
using Opc.Ua;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// A variable below an OPC UA object, e.g. <c>Motor/Speed</c>, whose value becomes one field of the object's value.
/// </summary>
/// <param name="Path">The browse names from the object down to the variable, e.g. <c>["Motor", "Speed"]</c>.</param>
/// <param name="NodeId">The variable.</param>
internal sealed record OpcUaObjectMember(IReadOnlyList<string> Path, NodeId NodeId);

/// <summary>
/// Finds the variables of OPC UA objects, so a data source can name an object and get all its values as one
/// structure instead of naming every variable.
/// </summary>
internal static class OpcUaObjectBrowser
{
    /// <summary>How many levels of child objects are followed below the configured object.</summary>
    internal const int MAX_DEPTH = 5;

    /// <summary>
    /// Members beyond this are left out, so a data source naming e.g. the <c>Objects</c> folder does not monitor
    /// the whole server.
    /// </summary>
    internal const int MAX_MEMBERS = 1_000;

    private const uint MAX_REFERENCES_PER_BROWSE = 1_000;

    /// <summary>Reads the node class of each node; <see cref="NodeClass.Unspecified"/> if it cannot be read.</summary>
    public static async Task<NodeClass[]> ReadNodeClassesAsync(
        ManagedSession session,
        IReadOnlyList<NodeId> nodeIds,
        CancellationToken cancellationToken
    )
    {
        if (nodeIds.Count == 0)
        {
            return [];
        }

        ReadValueId[] nodesToRead =
        [
            .. nodeIds.Select(id => new ReadValueId { NodeId = id, AttributeId = Attributes.NodeClass }),
        ];
        IReadOnlyList<DataValue> results = await session.ReadInChunksAsync(
            nodesToRead,
            TimestampsToReturn.Neither,
            cancellationToken
        );

        NodeClass[] nodeClasses = new NodeClass[nodeIds.Count];

        for (int i = 0; i < nodeClasses.Length; i++)
        {
            nodeClasses[i] = ToNodeClass(results[i]);
        }

        return nodeClasses;
    }

    /// <summary>The node class in a read of the <c>NodeClass</c> attribute; <see cref="NodeClass.Unspecified"/> if bad.</summary>
    public static NodeClass ToNodeClass(DataValue nodeClassValue)
    {
        return
            StatusCode.IsGood(nodeClassValue.StatusCode)
            && nodeClassValue.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy) is int value
            ? (NodeClass)value
            : NodeClass.Unspecified;
    }

    /// <summary>
    /// Returns the variables below <paramref name="objectId"/>: its own, and those of its child objects up to
    /// <see cref="MAX_DEPTH"/> levels down, in browse order. Children of variables are not included; the variable's
    /// value already holds them.
    /// </summary>
    /// <exception cref="ServiceResultException">Browsing failed.</exception>
    public static async Task<IReadOnlyList<OpcUaObjectMember>> BrowseMembersAsync(
        ManagedSession session,
        NodeId objectId,
        ILogger logger,
        CancellationToken cancellationToken
    )
    {
        List<OpcUaObjectMember> members = [];
        // Organizes references can form cycles, and an object can be reached on several paths.
        HashSet<NodeId> visited = [objectId];

        await BrowseAsync(objectId, [], depth: 0);

        return members;

        async Task BrowseAsync(NodeId parentId, string[] parentPath, int depth)
        {
            HashSet<string> names = new(StringComparer.Ordinal);

            foreach (ReferenceDescription reference in await BrowseChildrenAsync(session, parentId, cancellationToken))
            {
                NodeId childId = ExpandedNodeId.ToNodeId(reference.NodeId, session.NamespaceUris);
                string? name = reference.BrowseName.Name;

                // On another server, unnamed, or the same name twice (in different namespaces): no field for it.
                if (childId.IsNull || string.IsNullOrEmpty(name) || !names.Add(name) || !visited.Add(childId))
                {
                    continue;
                }

                string[] path = [.. parentPath, name];

                if (reference.NodeClass == NodeClass.Variable)
                {
                    if (members.Count == MAX_MEMBERS)
                    {
                        logger.LogWarning(
                            "OPC UA object {ObjectId} has more than {MaxMembers} variables; the rest are left out.",
                            objectId,
                            MAX_MEMBERS
                        );

                        return;
                    }

                    members.Add(new OpcUaObjectMember(path, childId));
                }
                else if (reference.NodeClass == NodeClass.Object && depth < MAX_DEPTH)
                {
                    await BrowseAsync(childId, path, depth + 1);

                    if (members.Count == MAX_MEMBERS)
                    {
                        return;
                    }
                }
            }
        }
    }

    /// <summary>The objects and variables <paramref name="parentId"/> references hierarchically.</summary>
    private static async Task<List<ReferenceDescription>> BrowseChildrenAsync(
        ManagedSession session,
        NodeId parentId,
        CancellationToken cancellationToken
    )
    {
        BrowseDescription description = new()
        {
            NodeId = parentId,
            BrowseDirection = BrowseDirection.Forward,
            // HasComponent, HasProperty, Organizes, ...; not HasTypeDefinition or HasModellingRule.
            ReferenceTypeId = ReferenceTypeIds.HierarchicalReferences,
            IncludeSubtypes = true,
            NodeClassMask = (uint)(NodeClass.Object | NodeClass.Variable),
            ResultMask = (uint)(BrowseResultMask.BrowseName | BrowseResultMask.NodeClass),
        };

        BrowseResponse response = await session.BrowseAsync(
            null,
            null!,
            MAX_REFERENCES_PER_BROWSE,
            new[] { description },
            cancellationToken
        );
        BrowseResult result = response.Results[0];
        List<ReferenceDescription> references = [];

        while (true)
        {
            if (StatusCode.IsBad(result.StatusCode))
            {
                throw new ServiceResultException(result.StatusCode, $"Could not browse OPC UA node {parentId}.");
            }

            references.AddRange(result.References.ToArray() ?? []);

            if (result.ContinuationPoint.IsEmpty)
            {
                return references;
            }

            BrowseNextResponse next = await session.BrowseNextAsync(
                null,
                false,
                new[] { result.ContinuationPoint },
                cancellationToken
            );
            result = next.Results[0];
        }
    }
}

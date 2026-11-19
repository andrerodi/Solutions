using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Client.ComplexTypes;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

/// <summary>
/// What a session's decoding depends on, as read from the server: its namespace table and the definitions of the
/// custom data types the session loaded.
/// </summary>
/// <remarks>
/// Taken at connect and again after the server session was replaced (e.g. a server restart), to tell whether the
/// server changed anything the session relies on, or the session can be kept.
/// </remarks>
/// <param name="NamespaceUris">The server's namespace table; NodeIds refer to it by index.</param>
/// <param name="DataTypeDefinitions">
/// The <c>DataTypeDefinition</c> attribute of every loaded custom data type, or <c>null</c> if it could not be read
/// (e.g. a server that only offers V1.03 type dictionaries).
/// </param>
internal sealed record ServerModelSnapshot(
    IReadOnlyList<string> NamespaceUris,
    IReadOnlyDictionary<NodeId, IEncodeable?> DataTypeDefinitions
)
{
    /// <summary>
    /// Loads the server's custom data types into the session, so structures can be decoded. Types the session
    /// already knows are skipped, so on an existing session this only adds new types.
    /// </summary>
    /// <returns>The ids of the data types this call loaded.</returns>
    public static async Task<IReadOnlyCollection<NodeId>> LoadComplexTypesAsync(
        ManagedSession session,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(session);

        using ComplexTypeSystem types = ComplexTypeSystemClientExtensions.Create(
            session,
            session.MessageContext.Telemetry
        );

        await types.LoadAsync(ct: cancellationToken);

        return
        [
            .. types
                .GetDefinedDataTypeIds()
                .Select(id => ExpandedNodeId.ToNodeId(id, session.NamespaceUris))
                .Where(id => !id.IsNull)
                .Distinct(),
        ];
    }

    /// <summary>Reads the namespace table and the definitions of <paramref name="dataTypeIds"/> from the server.</summary>
    /// <exception cref="ServiceResultException">The read failed.</exception>
    public static async Task<ServerModelSnapshot> ReadAsync(
        ManagedSession session,
        IReadOnlyCollection<NodeId> dataTypeIds,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dataTypeIds);

        NodeId[] ids = [.. dataTypeIds];
        ReadValueId[] nodesToRead =
        [
            new ReadValueId { NodeId = VariableIds.Server_NamespaceArray, AttributeId = Attributes.Value },
            .. ids.Select(id => new ReadValueId { NodeId = id, AttributeId = Attributes.DataTypeDefinition }),
        ];

        List<DataValue> results = new(nodesToRead.Length);
        uint maxNodesPerRead = session.OperationLimits.MaxNodesPerRead;
        int chunkSize = maxNodesPerRead is > 0 and < int.MaxValue ? (int)maxNodesPerRead : nodesToRead.Length;

        foreach (ReadValueId[] chunk in nodesToRead.Chunk(Math.Max(chunkSize, 1)))
        {
            ReadResponse response = await session.ReadAsync(
                null,
                0,
                TimestampsToReturn.Neither,
                chunk,
                cancellationToken
            );

            if (response.Results.Count != chunk.Length)
            {
                throw new ServiceResultException(
                    StatusCodes.BadUnexpectedError,
                    $"OPC UA server returned {response.Results.Count} values for {chunk.Length} nodes."
                );
            }

            foreach (DataValue result in response.Results)
            {
                results.Add(result);
            }
        }

        if (
            !StatusCode.IsGood(results[0].StatusCode)
            || ToObject(results[0]) is not string[] namespaceUris
        )
        {
            throw new ServiceResultException(
                StatusCodes.BadUnexpectedError,
                $"Could not read the namespace table of the OPC UA server: {results[0].StatusCode}."
            );
        }

        Dictionary<NodeId, IEncodeable?> definitions = new(ids.Length);

        for (int i = 0; i < ids.Length; i++)
        {
            definitions[ids[i]] = ToDefinition(results[i + 1], session.MessageContext);
        }

        return new ServerModelSnapshot(namespaceUris, definitions);
    }

    /// <summary>Returns this snapshot extended by <paramref name="dataTypeIds"/>, read from the server.</summary>
    public async Task<ServerModelSnapshot> AddDataTypesAsync(
        ManagedSession session,
        IReadOnlyCollection<NodeId> dataTypeIds,
        CancellationToken cancellationToken
    )
    {
        NodeId[] added = [.. dataTypeIds.Where(id => !DataTypeDefinitions.ContainsKey(id))];

        if (added.Length == 0)
        {
            return this;
        }

        ServerModelSnapshot read = await ReadAsync(session, added, cancellationToken);
        Dictionary<NodeId, IEncodeable?> definitions = new(DataTypeDefinitions);

        foreach ((NodeId id, IEncodeable? definition) in read.DataTypeDefinitions)
        {
            definitions[id] = definition;
        }

        return this with { DataTypeDefinitions = definitions };
    }

    /// <summary>
    /// Compares this (earlier) snapshot with <paramref name="current"/>, read later for the same data types.
    /// </summary>
    /// <returns>
    /// Why the session can no longer decode correctly, or <c>null</c> if nothing it relies on changed. Data types
    /// added to the server are no difference: they can be loaded into the existing session.
    /// </returns>
    public string? FindDifference(ServerModelSnapshot current)
    {
        ArgumentNullException.ThrowIfNull(current);

        if (!NamespaceUris.SequenceEqual(current.NamespaceUris, StringComparer.Ordinal))
        {
            return "the namespace table changed";
        }

        foreach ((NodeId id, IEncodeable? definition) in DataTypeDefinitions)
        {
            if (definition is null)
            {
                return $"the definition of data type {id} cannot be compared";
            }

            if (
                !current.DataTypeDefinitions.TryGetValue(id, out IEncodeable? currentDefinition)
                || currentDefinition is null
            )
            {
                return $"data type {id} no longer exists";
            }

            if (!definition.IsEqual(currentDefinition))
            {
                return $"the definition of data type {id} changed";
            }
        }

        return null;
    }

    private static IEncodeable? ToDefinition(DataValue value, IServiceMessageContext messageContext)
    {
        if (!StatusCode.IsGood(value.StatusCode))
        {
            return null;
        }

        return ToObject(value) switch
        {
            IEncodeable encodeable => encodeable,
            ExtensionObject extensionObject
                when extensionObject.TryGetValue(out IEncodeable? body, messageContext) => body,
            _ => null,
        };
    }

    private static object? ToObject(DataValue value)
    {
        return value.WrappedValue.AsBoxedObject(Variant.BoxingBehavior.Legacy);
    }
}

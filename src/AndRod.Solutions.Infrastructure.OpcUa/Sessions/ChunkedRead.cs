using Opc.Ua;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa.Sessions;

internal static class ChunkedRead
{
    /// <summary>
    /// Reads <paramref name="nodesToRead"/> in as many requests as the server's <c>MaxNodesPerRead</c> requires,
    /// with maxAge 0 (current values from the device, not values cached by the server).
    /// </summary>
    /// <returns>One result per node, in the order of <paramref name="nodesToRead"/>.</returns>
    /// <exception cref="ServiceResultException">The read failed, or the server returned a wrong number of results.</exception>
    public static async Task<IReadOnlyList<DataValue>> ReadInChunksAsync(
        this ManagedSession session,
        IReadOnlyList<ReadValueId> nodesToRead,
        TimestampsToReturn timestampsToReturn,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(nodesToRead);

        if (nodesToRead.Count == 0)
        {
            return [];
        }

        uint maxNodesPerRead = session.OperationLimits.MaxNodesPerRead;
        int chunkSize = maxNodesPerRead is > 0 and < int.MaxValue ? (int)maxNodesPerRead : nodesToRead.Count;
        List<DataValue> results = new(nodesToRead.Count);

        foreach (ReadValueId[] chunk in nodesToRead.Chunk(Math.Max(chunkSize, 1)))
        {
            ReadResponse response = await session.ReadAsync(
                null,
                0,
                timestampsToReturn,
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

            results.AddRange(response.Results);
        }

        return results;
    }
}

using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using Opc.Ua;
using Opc.Ua.Client;

namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// Maps OPC UA values to the protocol-neutral <see cref="DataPoint"/>.
/// </summary>
internal static class OpcUaDataPointMapper
{
    /// <summary>Maps an OPC UA status code onto the three <see cref="DataQuality"/> states.</summary>
    public static DataQuality ToQuality(StatusCode statusCode)
    {
        if (StatusCode.IsGood(statusCode))
        {
            return DataQuality.Good;
        }

        return StatusCode.IsUncertain(statusCode) ? DataQuality.Uncertain : DataQuality.Bad;
    }

    /// <summary>
    /// Maps a value read from <paramref name="variable"/> to a <see cref="DataPoint"/>.
    /// </summary>
    /// <param name="receivedAt">
    /// When the value was received. Also used as the source timestamp if the server sent neither a
    /// source nor a server timestamp.
    /// </param>
    /// <param name="messageContext">
    /// The session's message context, used to decode structures whose bodies are still encoded.
    /// </param>
    /// <remarks>The value contains only plain .NET types, see <see cref="OpcUaValueConverter"/>.</remarks>
    public static DataPoint ToDataPoint(
        DataSource source,
        DataSourceVariable variable,
        DataValue dataValue,
        DateTimeOffset receivedAt,
        IServiceMessageContext messageContext
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(messageContext);

        return new DataPoint(
            source.Id,
            source.Name,
            variable.Id,
            variable.Name,
            variable.Path,
            OpcUaValueConverter.ToPlainValue(dataValue.WrappedValue, messageContext),
            SourceTimestamp(dataValue, receivedAt),
            receivedAt,
            ToQuality(dataValue.StatusCode)
        );
    }

    /// <summary>The source timestamp, else the server timestamp, else <paramref name="fallback"/>.</summary>
    public static DateTimeOffset SourceTimestamp(DataValue dataValue, DateTimeOffset fallback)
    {
        if (!dataValue.SourceTimestamp.IsNull)
        {
            return dataValue.SourceTimestamp.ToDateTimeOffset();
        }

        return dataValue.ServerTimestamp.IsNull ? fallback : dataValue.ServerTimestamp.ToDateTimeOffset();
    }

    /// <summary>
    /// Parses with the session's namespace table, so <c>nsu=</c> paths work. An invalid path yields
    /// <see cref="NodeId.Null"/>, for which the server reports a bad status, i.e. a <see cref="DataQuality.Bad"/> value.
    /// </summary>
    public static NodeId ParseNodeId(ManagedSession session, string path) =>
        NodeId.TryParse(session.MessageContext, path, out NodeId nodeId) ? nodeId : NodeId.Null;

    /// <summary>The status code a failed service call reports, or <c>BadUnexpectedError</c> for any other error.</summary>
    public static StatusCode StatusCodeOf(Exception error) =>
        error is ServiceResultException serviceError ? serviceError.StatusCode : StatusCodes.BadUnexpectedError;
}

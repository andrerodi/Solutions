using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;

namespace AndRod.Solutions.Application.DataPoints;

/// <summary>
/// A single value read from a <see cref="DataSourceVariable"/>, e.g. "Machine1.Temperature was 73.4 at 10:42:01".
/// </summary>
/// <remarks>
/// This is the neutral format between connectors and publishers: a connector maps its protocol's native
/// value (e.g. an OPC UA <c>DataValue</c>) to a <see cref="DataPoint"/>, and a publisher maps a
/// <see cref="DataPoint"/> to its protocol's message. Neither side knows about the other's protocol.
/// </remarks>
/// <param name="SourceId">The data source the value was read from.</param>
/// <param name="SourceName">The name of that data source, e.g. <c>Press-01</c>.</param>
/// <param name="VariableId">The configured variable the value belongs to.</param>
/// <param name="VariableName">The human readable name of that variable, e.g. <c>Temperature</c>.</param>
/// <param name="Path">The variable's path within its source, e.g. <c>ns=2;s=Machine1.Temperature</c>.</param>
/// <param name="Value">The value, e.g. <c>73.4</c>, <c>true</c> or <c>"Running"</c>; <c>null</c> if the source reported none.</param>
/// <param name="SourceTimestamp">When the source sampled the value.</param>
/// <param name="ReceivedTimestamp">When this system received the value.</param>
/// <param name="Quality">Whether the value can be trusted.</param>
public sealed record DataPoint(
    DataSourceId SourceId,
    string SourceName,
    DataSourceVariableId VariableId,
    string VariableName,
    string Path,
    object? Value,
    DateTimeOffset SourceTimestamp,
    DateTimeOffset ReceivedTimestamp,
    DataQuality Quality
);

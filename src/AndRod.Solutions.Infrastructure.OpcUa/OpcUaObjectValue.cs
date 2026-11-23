using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa;

/// <summary>
/// The value of a data source variable that names an OPC UA object: the latest values of the object's
/// <see cref="Members"/>, combined into one structure, e.g.
/// <c>{ "Pressure": 100065, "Motor": { "Running": true, "Speed": 1200 } }</c>.
/// </summary>
/// <remarks>Thread-safe: values can be set while another thread creates data points.</remarks>
internal sealed class OpcUaObjectValue
{
    private readonly Lock _lock = new();
    private readonly DataValue?[] _values;

    public OpcUaObjectValue(DataSourceVariable variable, IReadOnlyList<OpcUaObjectMember> members)
    {
        ArgumentNullException.ThrowIfNull(variable);
        ArgumentNullException.ThrowIfNull(members);

        Variable = variable;
        Members = members;
        _values = new DataValue?[members.Count];
    }

    public DataSourceVariable Variable { get; }

    public IReadOnlyList<OpcUaObjectMember> Members { get; }

    /// <summary>Stores the latest value of <c>Members[memberIndex]</c>.</summary>
    public void SetValue(int memberIndex, DataValue value)
    {
        lock (_lock)
        {
            _values[memberIndex] = value;
        }
    }

    /// <summary>
    /// The object's value as a data point: a field per member, <c>null</c> for members without a value yet.
    /// </summary>
    /// <remarks>
    /// The source timestamp is that of the most recent member value. The quality is the worst of the members;
    /// <see cref="DataQuality.Uncertain"/> as long as a member has no value yet.
    /// </remarks>
    public DataPoint ToDataPoint(
        DataSource source,
        DateTimeOffset receivedAt,
        IServiceMessageContext messageContext
    )
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(messageContext);

        Dictionary<string, object?> root = new(StringComparer.Ordinal);
        DataQuality quality = DataQuality.Good;
        DateTimeOffset? sourceTimestamp = null;

        lock (_lock)
        {
            for (int i = 0; i < Members.Count; i++)
            {
                DataValue? value = _values[i];
                DataQuality memberQuality = DataQuality.Uncertain;
                object? plainValue = null;

                if (value is { } received)
                {
                    plainValue = OpcUaValueConverter.ToPlainValue(received.WrappedValue, messageContext);
                    memberQuality = OpcUaDataPointMapper.ToQuality(received.StatusCode);
                    DateTimeOffset timestamp = OpcUaDataPointMapper.SourceTimestamp(received, receivedAt);
                    sourceTimestamp = sourceTimestamp is { } latest && latest >= timestamp ? latest : timestamp;
                }

                quality = Worse(quality, memberQuality);
                Set(root, Members[i].Path, plainValue);
            }
        }

        return new DataPoint(
            source.Id,
            source.Name,
            Variable.Id,
            Variable.Name,
            Variable.Path,
            root,
            sourceTimestamp ?? receivedAt,
            receivedAt,
            quality
        );
    }

    private static void Set(Dictionary<string, object?> root, IReadOnlyList<string> path, object? value)
    {
        Dictionary<string, object?> parent = root;

        for (int i = 0; i < path.Count - 1; i++)
        {
            if (!parent.TryGetValue(path[i], out object? child))
            {
                child = new Dictionary<string, object?>(StringComparer.Ordinal);
                parent[path[i]] = child;
            }

            // A variable and an object of the same name: the object's members cannot be added below it.
            if (child is not Dictionary<string, object?> childObject)
            {
                return;
            }

            parent = childObject;
        }

        parent.TryAdd(path[^1], value);
    }

    private static DataQuality Worse(DataQuality a, DataQuality b)
    {
        static int Rank(DataQuality quality) =>
            quality switch
            {
                DataQuality.Good => 0,
                DataQuality.Uncertain => 1,
                _ => 2,
            };

        return Rank(a) >= Rank(b) ? a : b;
    }
}

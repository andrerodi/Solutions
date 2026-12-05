using System.Diagnostics.Metrics;
using AndRod.Solutions.Domain.Routes;

namespace AndRod.Solutions.Application.Routes.Running;

/// <summary>
/// The metrics of the running routes, under the meter <see cref="METER_NAME"/>. Registered as a singleton; recorded by
/// <see cref="RouteRunner"/>.
/// </summary>
/// <remarks>Tagged per route (<see cref="TAG_ROUTE_ID"/>), never per variable.</remarks>
public sealed class RouteMetrics
{
    public const string METER_NAME = "AndRod.Solutions.Routes";

    public const string TAG_ROUTE_ID = "androd.route.id";

    private readonly Counter<long> _forwarded;

    public RouteMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        Meter meter = meterFactory.Create(METER_NAME);

        _forwarded = meter.CreateCounter<long>(
            "androd.route.datapoints.forwarded",
            "{datapoint}",
            "Data points a route took from its sources and handed to its targets. A source in several routes counts "
                + "for each of them."
        );
    }

    /// <summary>The tag of a route, made once per route rather than per data point.</summary>
    public static KeyValuePair<string, object?> RouteTag(RouteId routeId) =>
        new(TAG_ROUTE_ID, routeId.Value.ToString());

    public void RecordForwarded(KeyValuePair<string, object?> routeTag) => _forwarded.Add(1, routeTag);
}

using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using AndRod.Solutions.Domain.Routes;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets.GetDataTargets;

internal sealed class GetDataTargetsQueryHandler(IAppDbContext db)
    : IQueryHandler<GetDataTargetsQuery, IReadOnlyList<DataTargetSummary>>
{
    public async ValueTask<IReadOnlyList<DataTargetSummary>> Handle(
        GetDataTargetsQuery query,
        CancellationToken cancellationToken
    )
    {
        // Few rows: loaded whole and mapped in memory, so the per-protocol configuration needs no SQL casts.
        List<DataTarget> targets = await db.DataTargets.AsNoTracking().ToListAsync(cancellationToken);
        // Routes come with their targets; flattened in memory, as SQLite cannot translate the SelectMany.
        List<Route> routes = await db.Routes.AsNoTracking().ToListAsync(cancellationToken);
        ILookup<DataTargetId, string> routeNames = routes
            .SelectMany(r => r.Targets.Select(t => (t.TargetId, r.Name)))
            .ToLookup(r => r.TargetId, r => r.Name);

        return
        [
            .. targets
                .Select(target => Summarize(target, [.. routeNames[target.Id].Order(StringComparer.OrdinalIgnoreCase)]))
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase),
        ];
    }

    private static DataTargetSummary Summarize(DataTarget target, IReadOnlyList<string> routeNames) =>
        target switch
        {
            MqttDataTarget mqtt => new(
                target.Id,
                target.Name,
                DataTargetKind.Mqtt,
                mqtt.Configuration.BrokerUrl.ToString(),
                mqtt.Configuration.TopicDisplay,
                routeNames
            ),
            RabbitMqDataTarget rabbit => new(
                target.Id,
                target.Name,
                DataTargetKind.RabbitMq,
                rabbit.Configuration.BrokerUrl.ToString(),
                $"{(rabbit.Configuration.Exchange.Length == 0 ? "(default exchange)" : rabbit.Configuration.Exchange)} → {rabbit.Configuration.RoutingKey}",
                routeNames
            ),
            _ => throw new NotSupportedException($"Unknown data target type '{target.GetType().Name}'."),
        };
}

using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets.Mqtt.GetMqttDataTarget;

internal sealed class GetMqttDataTargetQueryHandler(IAppDbContext db)
    : IQueryHandler<GetMqttDataTargetQuery, Result<MqttDataTargetDetails>>
{
    public async ValueTask<Result<MqttDataTargetDetails>> Handle(
        GetMqttDataTargetQuery query,
        CancellationToken cancellationToken
    )
    {
        MqttDataTarget? target = await db
            .DataTargets.AsNoTracking()
            .OfType<MqttDataTarget>()
            .SingleOrDefaultAsync(t => t.Id == query.Id, cancellationToken);

        return target is null
            ? Result.NotFound($"MQTT data target '{query.Id}' does not exist.")
            : new MqttDataTargetDetails(
                target.Id,
                target.Version,
                target.Name,
                target.Configuration.BrokerUrl.ToString(),
                [.. target.Configuration.TopicLevels],
                target.Configuration.MinimumQuality,
                [.. target.Configuration.RejectedTopicLevels]
            );
    }
}

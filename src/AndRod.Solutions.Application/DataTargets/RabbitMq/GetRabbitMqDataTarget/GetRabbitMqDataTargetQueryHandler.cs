using AndRod.Solutions.Application.Persistence;
using AndRod.Solutions.Domain.DataTargets.RabbitMq;
using Ardalis.Result;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Application.DataTargets.RabbitMq.GetRabbitMqDataTarget;

internal sealed class GetRabbitMqDataTargetQueryHandler(IAppDbContext db)
    : IQueryHandler<GetRabbitMqDataTargetQuery, Result<RabbitMqDataTargetDetails>>
{
    public async ValueTask<Result<RabbitMqDataTargetDetails>> Handle(
        GetRabbitMqDataTargetQuery query,
        CancellationToken cancellationToken
    )
    {
        RabbitMqDataTarget? target = await db
            .DataTargets.AsNoTracking()
            .OfType<RabbitMqDataTarget>()
            .SingleOrDefaultAsync(t => t.Id == query.Id, cancellationToken);

        return target is null
            ? Result.NotFound($"RabbitMQ data target '{query.Id}' does not exist.")
            : new RabbitMqDataTargetDetails(
                target.Id,
                target.Version,
                target.Name,
                target.Configuration.BrokerUrl.ToString(),
                target.Configuration.Exchange,
                target.Configuration.RoutingKey
            );
    }
}

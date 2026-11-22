using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Events;
using AndRod.Solutions.Base.Domain.Identifiers;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using FluentValidation;
using Vogen;

namespace AndRod.Solutions.Domain.Routes;

/// <summary>Identity of the <see cref="Route"/> aggregate.</summary>
[ValueObject<Guid>(conversions: Conversions.SystemTextJson)]
public readonly partial struct RouteId : IStronglyTypedId<RouteId, Guid>
{
    public static RouteId New() => From(Guid.CreateVersion7());

    private static Validation Validate(Guid input)
    {
        return input.Validate<RouteId>();
    }
}

/// <summary>
/// Sends everything read from one <see cref="DataSource"/> to one or more <see cref="DataTarget"/>s.
/// </summary>
/// <remarks>
/// Source and targets are separate aggregates and are referenced by id only. Whether they exist is
/// checked by the application layer when the route is created or changed, and enforced by foreign keys
/// in the database.
/// </remarks>
public sealed class Route : AggregateRoot<RouteId>
{
#pragma warning disable CS8618 // EF Core sets Name during rehydration.
    private Route() { } // EF
#pragma warning restore CS8618

    private Route(string name, DataSourceId sourceId)
        : base(RouteId.New())
    {
        Name = name;
        SourceId = sourceId;
    }

    /// <summary>The unique name of the route.</summary>
    public string Name { get; private set; }

    /// <summary>The data source whose values this route forwards.</summary>
    public DataSourceId SourceId { get; private set; }

    private readonly List<RouteTarget> _targets = [];

    /// <summary>The data targets the values are sent to.</summary>
    public IReadOnlyCollection<RouteTarget> Targets => _targets.AsReadOnly();

    /// <summary>
    /// Creates a route from <paramref name="sourceId"/> to <paramref name="targetIds"/>.
    /// Duplicate target ids are ignored.
    /// </summary>
    public static Route Create(
        string name,
        DataSourceId sourceId,
        IEnumerable<DataTargetId> targetIds
    )
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(targetIds);

        Route route = new(name, sourceId);

        foreach (DataTargetId targetId in targetIds)
        {
            route.AddTarget(targetId);
        }

        return route;
    }

    /// <summary>Gives the route a new name. Uniqueness is checked by the application layer.</summary>
    public void Rename(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        Name = name;
    }

    /// <summary>Reads from another data source. Whether it exists is checked by the application layer.</summary>
    public void ChangeSource(DataSourceId sourceId)
    {
        if (SourceId == sourceId)
        {
            return;
        }

        DataSourceId previous = SourceId;
        SourceId = sourceId;
        RaiseDomainEvent(new RouteSourceChangedDomainEvent(Id, previous, sourceId));
    }

    /// <summary>
    /// Sends to exactly <paramref name="targetIds"/>: adds the missing targets and removes the others.
    /// Targets that stay keep their identity.
    /// </summary>
    public void SetTargets(IEnumerable<DataTargetId> targetIds)
    {
        ArgumentNullException.ThrowIfNull(targetIds);

        HashSet<DataTargetId> wanted = [.. targetIds];

        foreach (DataTargetId removed in _targets.Select(t => t.TargetId).Where(id => !wanted.Contains(id)).ToList())
        {
            RemoveTarget(removed);
        }

        foreach (DataTargetId targetId in wanted)
        {
            AddTarget(targetId);
        }
    }

    /// <summary>Adds a target. Does nothing if the route already sends to it.</summary>
    public void AddTarget(DataTargetId targetId)
    {
        if (_targets.Any(t => t.TargetId == targetId))
        {
            return;
        }

        _targets.Add(RouteTarget.Create(targetId));
        RaiseDomainEvent(new RouteTargetAddedDomainEvent(Id, targetId));
    }

    /// <summary>Removes a target. Does nothing if the route does not send to it.</summary>
    public void RemoveTarget(DataTargetId targetId)
    {
        RouteTarget? target = _targets.Find(t => t.TargetId == targetId);

        if (target is not null && _targets.Remove(target))
        {
            RaiseDomainEvent(new RouteTargetRemovedDomainEvent(Id, targetId));
        }
    }
}

internal sealed class RouteValidator : AbstractValidator<Route>
{
    public RouteValidator(IValidator<IAggregateRoot> aggregateRootValidator)
    {
        Include(aggregateRootValidator);

        RuleFor(x => x.Name)
            .NotEmpty()
            .WithMessage("Route name must not be empty.")
            .MinimumLength(3)
            .WithMessage("Route name must be at least 3 characters long.")
            .MaximumLength(100)
            .WithMessage("Route name must not exceed 100 characters.");

        RuleFor(x => x.SourceId)
            .Must(id => id.IsInitialized())
            .WithMessage("Route source is required.");

        RuleFor(x => x.Targets)
            .NotEmpty()
            .WithMessage("Route must have at least one target.");

        RuleForEach(x => x.Targets).SetValidator(RouteTargetValidator.Instance);
    }
}

/// <summary>Raised when a <see cref="Route"/> reads from another <see cref="DataSource"/>.</summary>
internal sealed record RouteSourceChangedDomainEvent(
    RouteId RouteId,
    DataSourceId PreviousSourceId,
    DataSourceId SourceId
) : DomainEvent;

/// <summary>Raised when a <see cref="Route"/> starts sending to a <see cref="DataTarget"/>.</summary>
internal sealed record RouteTargetAddedDomainEvent(RouteId RouteId, DataTargetId TargetId)
    : DomainEvent;

/// <summary>Raised when a <see cref="Route"/> stops sending to a <see cref="DataTarget"/>.</summary>
internal sealed record RouteTargetRemovedDomainEvent(RouteId RouteId, DataTargetId TargetId)
    : DomainEvent;

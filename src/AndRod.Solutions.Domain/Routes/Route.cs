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
/// Sends everything read from its <see cref="DataSource"/>s to one or more <see cref="DataTarget"/>s.
/// </summary>
/// <remarks>
/// Sources and targets are separate aggregates and are referenced by id only. Whether they exist is
/// checked by the application layer when the route is created or changed, and enforced by foreign keys
/// in the database.
/// </remarks>
public sealed class Route : AggregateRoot<RouteId>
{
#pragma warning disable CS8618 // EF Core sets Name during rehydration.
    private Route() { } // EF
#pragma warning restore CS8618

    private Route(string name)
        : base(RouteId.New())
    {
        Name = name;
    }

    /// <summary>The unique name of the route.</summary>
    public string Name { get; private set; }

    private readonly List<RouteSource> _sources = [];

    /// <summary>The data sources whose values this route forwards.</summary>
    public IReadOnlyCollection<RouteSource> Sources => _sources.AsReadOnly();

    private readonly List<RouteTarget> _targets = [];

    /// <summary>The data targets the values are sent to.</summary>
    public IReadOnlyCollection<RouteTarget> Targets => _targets.AsReadOnly();

    /// <summary>
    /// Creates a route from <paramref name="sourceIds"/> to <paramref name="targetIds"/>.
    /// Duplicate source and target ids are ignored.
    /// </summary>
    public static Route Create(
        string name,
        IEnumerable<DataSourceId> sourceIds,
        IEnumerable<DataTargetId> targetIds
    )
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(sourceIds);
        ArgumentNullException.ThrowIfNull(targetIds);

        Route route = new(name);

        foreach (DataSourceId sourceId in sourceIds)
        {
            route.AddSource(sourceId);
        }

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

    /// <summary>
    /// Reads from exactly <paramref name="sourceIds"/>: adds the missing sources and removes the others.
    /// Sources that stay keep their identity. Whether they exist is checked by the application layer.
    /// </summary>
    public void SetSources(IEnumerable<DataSourceId> sourceIds)
    {
        ArgumentNullException.ThrowIfNull(sourceIds);

        HashSet<DataSourceId> wanted = [.. sourceIds];

        foreach (DataSourceId removed in _sources.Select(x => x.SourceId).Where(id => !wanted.Contains(id)).ToList())
        {
            RemoveSource(removed);
        }

        foreach (DataSourceId sourceId in wanted)
        {
            AddSource(sourceId);
        }
    }

    /// <summary>Adds a source. Does nothing if the route already reads from it.</summary>
    public void AddSource(DataSourceId sourceId)
    {
        if (_sources.Any(x => x.SourceId == sourceId))
        {
            return;
        }

        _sources.Add(RouteSource.Create(sourceId));
        RaiseDomainEvent(new RouteSourceAddedDomainEvent(Id, sourceId));
    }

    /// <summary>Removes a source. Does nothing if the route does not read from it.</summary>
    public void RemoveSource(DataSourceId sourceId)
    {
        RouteSource? source = _sources.Find(x => x.SourceId == sourceId);

        if (source is not null && _sources.Remove(source))
        {
            RaiseDomainEvent(new RouteSourceRemovedDomainEvent(Id, sourceId));
        }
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

        RuleFor(x => x.Sources).NotEmpty().WithMessage("Route must have at least one source.");

        RuleForEach(x => x.Sources).SetValidator(RouteSourceValidator.Instance);

        RuleFor(x => x.Targets).NotEmpty().WithMessage("Route must have at least one target.");

        RuleForEach(x => x.Targets).SetValidator(RouteTargetValidator.Instance);
    }
}

/// <summary>Raised when a <see cref="Route"/> starts reading from a <see cref="DataSource"/>.</summary>
public sealed record RouteSourceAddedDomainEvent(RouteId RouteId, DataSourceId SourceId) : DomainEvent;

/// <summary>Raised when a <see cref="Route"/> stops reading from a <see cref="DataSource"/>.</summary>
public sealed record RouteSourceRemovedDomainEvent(RouteId RouteId, DataSourceId SourceId) : DomainEvent;

/// <summary>Raised when a <see cref="Route"/> starts sending to a <see cref="DataTarget"/>.</summary>
public sealed record RouteTargetAddedDomainEvent(RouteId RouteId, DataTargetId TargetId) : DomainEvent;

/// <summary>Raised when a <see cref="Route"/> stops sending to a <see cref="DataTarget"/>.</summary>
public sealed record RouteTargetRemovedDomainEvent(RouteId RouteId, DataTargetId TargetId) : DomainEvent;

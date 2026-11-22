using AndRod.Solutions.Base.Domain.Entities;
using AndRod.Solutions.Base.Domain.Events;
using AndRod.Solutions.Base.DependencyInjection;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DependencyInjection;
using AndRod.Solutions.Domain.Routes;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.Extensions.DependencyInjection;

namespace AndRod.Solutions.Domain.Tests.Routes;

public class RouteTests
{
    private static readonly DataSourceId SourceId = DataSourceId.New();
    private static readonly DataTargetId TargetA = DataTargetId.New();
    private static readonly DataTargetId TargetB = DataTargetId.New();

    [Fact]
    public void Create_SetsNameSourceAndTargets()
    {
        Route route = Route.Create("Line 1 to brokers", SourceId, [TargetA, TargetB]);

        Assert.True(route.Id.IsInitialized());
        Assert.Equal("Line 1 to brokers", route.Name);
        Assert.Equal(SourceId, route.SourceId);
        Assert.Equal([TargetA, TargetB], route.Targets.Select(t => t.TargetId));
        Assert.All(route.Targets, t => Assert.True(t.Id.IsInitialized()));
    }

    [Fact]
    public void Create_DuplicateTargetIds_AreAddedOnce()
    {
        Route route = Route.Create("Line 1", SourceId, [TargetA, TargetA]);

        Assert.Single(route.Targets);
    }

    [Fact]
    public void Create_RaisesTargetAddedPerTarget()
    {
        Route route = Route.Create("Line 1", SourceId, [TargetA, TargetB]);

        IDomainEvent[] events = [.. route.DequeueDomainEvents()];

        Assert.Equal(2, events.Length);
        Assert.All(events, e => Assert.IsType<RouteTargetAddedDomainEvent>(e));
    }

    [Fact]
    public void Create_NullName_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Route.Create(null!, SourceId, [TargetA]));
    }

    [Fact]
    public void Create_NullTargets_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => Route.Create("Line 1", SourceId, null!));
    }

    [Fact]
    public void AddTarget_ExistingTarget_DoesNothing()
    {
        Route route = Route.Create("Line 1", SourceId, [TargetA]);
        _ = route.DequeueDomainEvents().ToList();

        route.AddTarget(TargetA);

        Assert.Single(route.Targets);
        Assert.Empty(route.DequeueDomainEvents());
    }

    [Fact]
    public void RemoveTarget_RemovesAndRaisesEvent()
    {
        Route route = Route.Create("Line 1", SourceId, [TargetA, TargetB]);
        _ = route.DequeueDomainEvents().ToList();

        route.RemoveTarget(TargetA);

        Assert.Equal([TargetB], route.Targets.Select(t => t.TargetId));
        RouteTargetRemovedDomainEvent removed = Assert.IsType<RouteTargetRemovedDomainEvent>(
            Assert.Single(route.DequeueDomainEvents())
        );
        Assert.Equal(TargetA, removed.TargetId);
    }

    [Fact]
    public void SetTargets_AddsMissingRemovesOthersAndKeepsStayingOnes()
    {
        DataTargetId targetC = DataTargetId.New();
        Route route = Route.Create("Line 1", SourceId, [TargetA, TargetB]);
        RouteTarget staying = route.Targets.Single(t => t.TargetId == TargetB);
        _ = route.DequeueDomainEvents().ToList();

        route.SetTargets([TargetB, targetC, targetC]);

        Assert.Equal(new HashSet<DataTargetId> { TargetB, targetC }, route.Targets.Select(t => t.TargetId).ToHashSet());
        Assert.Same(staying, route.Targets.Single(t => t.TargetId == TargetB));
        IDomainEvent[] events = [.. route.DequeueDomainEvents()];
        Assert.Contains(events, e => e is RouteTargetRemovedDomainEvent { TargetId: var id } && id == TargetA);
        Assert.Contains(events, e => e is RouteTargetAddedDomainEvent { TargetId: var id } && id == targetC);
        Assert.Equal(2, events.Length);
    }

    [Fact]
    public void ChangeSource_ToOtherSource_ChangesAndRaisesEvent()
    {
        DataSourceId other = DataSourceId.New();
        Route route = Route.Create("Line 1", SourceId, [TargetA]);
        _ = route.DequeueDomainEvents().ToList();

        route.ChangeSource(other);

        Assert.Equal(other, route.SourceId);
        Assert.IsType<RouteSourceChangedDomainEvent>(Assert.Single(route.DequeueDomainEvents()));
    }

    [Fact]
    public void ChangeSource_ToSameSource_DoesNothing()
    {
        Route route = Route.Create("Line 1", SourceId, [TargetA]);
        _ = route.DequeueDomainEvents().ToList();

        route.ChangeSource(SourceId);

        Assert.Empty(route.DequeueDomainEvents());
    }

    [Fact]
    public void Rename_ChangesName()
    {
        Route route = Route.Create("Line 1", SourceId, [TargetA]);

        route.Rename("Line 2");

        Assert.Equal("Line 2", route.Name);
    }

    [Fact]
    public void RemoveTarget_UnknownTarget_DoesNothing()
    {
        Route route = Route.Create("Line 1", SourceId, [TargetA]);
        _ = route.DequeueDomainEvents().ToList();

        route.RemoveTarget(TargetB);

        Assert.Single(route.Targets);
        Assert.Empty(route.DequeueDomainEvents());
    }
}

public class RouteValidatorTests
{
    private readonly RouteValidator _validator = new(new InlineValidator<IAggregateRoot>());

    [Fact]
    public void ValidRoute_IsValid()
    {
        Route route = Route.Create("Line 1", DataSourceId.New(), [DataTargetId.New()]);

        Assert.True(_validator.Validate(route).IsValid);
    }

    [Fact]
    public void NoTargets_ReportsError()
    {
        Route route = Route.Create("Line 1", DataSourceId.New(), []);

        ValidationResult result = _validator.Validate(route);

        Assert.Contains(result.Errors, e => e.ErrorMessage == "Route must have at least one target.");
    }

    [Fact]
    public void LastTargetRemoved_ReportsError()
    {
        DataTargetId target = DataTargetId.New();
        Route route = Route.Create("Line 1", DataSourceId.New(), [target]);

        route.RemoveTarget(target);

        Assert.False(_validator.Validate(route).IsValid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    public void TooShortName_ReportsError(string name)
    {
        Route route = Route.Create(name, DataSourceId.New(), [DataTargetId.New()]);

        Assert.False(_validator.Validate(route).IsValid);
    }

    [Fact]
    public void TooLongName_ReportsError()
    {
        Route route = Route.Create(new string('a', 101), DataSourceId.New(), [DataTargetId.New()]);

        ValidationResult result = _validator.Validate(route);

        Assert.Contains(
            result.Errors,
            e => e.ErrorMessage == "Route name must not exceed 100 characters."
        );
    }

    [Fact]
    public void AddDomainServices_ResolvesRouteValidator()
    {
        using ServiceProvider provider = new ServiceCollection()
            .AddBase()
            .AddDomainServices()
            .BuildServiceProvider();
        using IServiceScope scope = provider.CreateScope();

        IValidator<Route> validator = scope.ServiceProvider.GetRequiredService<IValidator<Route>>();

        Assert.True(
            validator.Validate(Route.Create("Line 1", DataSourceId.New(), [DataTargetId.New()])).IsValid
        );
    }
}

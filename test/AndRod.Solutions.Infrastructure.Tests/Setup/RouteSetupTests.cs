using AndRod.Solutions.Application.Routes.DeleteRoute;
using AndRod.Solutions.Application.Routes.GetRoute;
using AndRod.Solutions.Application.Routes.GetRoutes;
using AndRod.Solutions.Application.Routes.UpdateRoute;
using AndRod.Solutions.Base.Domain.ValueObjects;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.Routes;
using AndRod.Solutions.Infrastructure.Persistence;
using Ardalis.Result;
using Microsoft.EntityFrameworkCore;

namespace AndRod.Solutions.Infrastructure.Tests.Setup;

public sealed class RouteSetupTests : IAsyncDisposable
{
    private readonly MediatorTestHost _host = new();
    private readonly OpcUaDataSource _line1 = Source("Line 1");
    private readonly OpcUaDataSource _line2 = Source("Line 2");
    private readonly MqttDataTarget _a = Target("Broker A");
    private readonly MqttDataTarget _b = Target("Broker B");
    private readonly Route _route;

    public RouteSetupTests()
    {
        _route = Route.Create("Line 1 to A", [_line1.Id], [_a.Id]);
        _host.Seed(_line1, _line2, _a, _b, _route);
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    private static OpcUaDataSource Source(string name) =>
        OpcUaDataSource.Create(
            name,
            OpcUaDataSourceConfiguration.Create(new Uri("opc.tcp://plc:4840"), "None", "anonymous", Secret.Empty)
        );

    private static MqttDataTarget Target(string name) =>
        MqttDataTarget.Create(
            name,
            MqttDataTargetConfiguration.Create(new Uri("mqtt://broker"), [MqttTopicLevel.Path])
        );

    private async Task<RouteDetails> DetailsAsync() => (await _host.QueryAsync(new GetRouteQuery(_route.Id))).Value;

    [Fact]
    public async Task Update_ChangesNameSourcesAndTargets()
    {
        RouteDetails details = await DetailsAsync();

        Result updated = await _host.SendAsync(
            new UpdateRouteCommand(_route.Id, details.Version, "Line 2 to B", [_line1.Id, _line2.Id], [_b.Id])
        );

        Assert.True(updated.IsSuccess, string.Join("; ", updated.Errors));
        RouteSummary summary = Assert.Single(await _host.QueryAsync(new GetRoutesQuery()));
        Assert.Equal("Line 2 to B", summary.Name);
        Assert.Equal(["Line 1", "Line 2"], summary.Sources.Select(x => x.Name));
        Assert.Equal(
            new HashSet<DataSourceId> { _line1.Id, _line2.Id },
            (await DetailsAsync()).SourceIds.ToHashSet()
        );
        Assert.Equal(["Broker B"], summary.Targets.Select(t => t.Name));
    }

    [Fact]
    public async Task Update_AddingTarget_KeepsExistingOne()
    {
        RouteDetails details = await DetailsAsync();

        RouteTargetId kept = _route.Targets.Single().Id;

        await _host.SendAsync(
            new UpdateRouteCommand(_route.Id, details.Version, "Line 1 to A", [_line1.Id], [_a.Id, _b.Id])
        );

        await using AppDbContext db = _host.Db.CreateContext();
        Route stored = await db.Routes.SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new HashSet<DataTargetId> { _a.Id, _b.Id }, stored.Targets.Select(t => t.TargetId).ToHashSet());
        Assert.Equal(kept, stored.Targets.Single(t => t.TargetId == _a.Id).Id);
    }

    [Fact]
    public async Task Update_NoSources_IsInvalid()
    {
        RouteDetails details = await DetailsAsync();

        Result updated = await _host.SendAsync(
            new UpdateRouteCommand(_route.Id, details.Version, "Line 1 to A", [], [_a.Id])
        );

        Assert.Equal(ResultStatus.Invalid, updated.Status);
    }

    [Fact]
    public async Task Update_UnknownSource_IsNotFound()
    {
        RouteDetails details = await DetailsAsync();

        Result updated = await _host.SendAsync(
            new UpdateRouteCommand(_route.Id, details.Version, "Line 1 to A", [DataSourceId.New()], [_a.Id])
        );

        Assert.Equal(ResultStatus.NotFound, updated.Status);
    }

    [Fact]
    public async Task Update_NoTargets_IsInvalid()
    {
        RouteDetails details = await DetailsAsync();

        Result updated = await _host.SendAsync(
            new UpdateRouteCommand(_route.Id, details.Version, "Line 1 to A", [_line1.Id], [])
        );

        Assert.Equal(ResultStatus.Invalid, updated.Status);
    }

    [Fact]
    public async Task Update_UnknownTarget_IsNotFound()
    {
        RouteDetails details = await DetailsAsync();

        Result updated = await _host.SendAsync(
            new UpdateRouteCommand(_route.Id, details.Version, "Line 1 to A", [_line1.Id], [DataTargetId.New()])
        );

        Assert.Equal(ResultStatus.NotFound, updated.Status);
    }

    [Fact]
    public async Task Update_StaleVersion_IsConflict()
    {
        long staleVersion = (await DetailsAsync()).Version;
        await _host.SendAsync(new UpdateRouteCommand(_route.Id, staleVersion, "Renamed", [_line1.Id], [_a.Id]));

        Result updated = await _host.SendAsync(
            new UpdateRouteCommand(_route.Id, staleVersion, "Again", [_line1.Id], [_a.Id])
        );

        Assert.Equal(ResultStatus.Conflict, updated.Status);
        Assert.Equal("Renamed", (await DetailsAsync()).Name);
    }

    [Fact]
    public async Task Delete_RemovesRouteAndFreesItsSourceAndTargets()
    {
        Result deleted = await _host.SendAsync(new DeleteRouteCommand(_route.Id));

        Assert.True(deleted.IsSuccess);
        Assert.Empty(await _host.QueryAsync(new GetRoutesQuery()));
    }
}

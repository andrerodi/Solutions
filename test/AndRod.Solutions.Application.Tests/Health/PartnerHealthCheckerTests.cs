using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Application.Health;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using Ardalis.Result;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace AndRod.Solutions.Application.Tests.Health;

public sealed class PartnerHealthCheckerTests
{
    private readonly OpcUaDataSource _source = OpcUaDataSource.Create("Line 1");
    private readonly MqttDataTarget _target = MqttDataTarget.Create(
        "Broker",
        MqttDataTargetConfiguration.Create(new Uri("mqtt://localhost"), [MqttTopicLevel.Literal("plant")])
    );

    private readonly IDataSourceConnectorFactory _connectors = Substitute.For<IDataSourceConnectorFactory>();
    private readonly IDataTargetPublisherFactory _publishers = Substitute.For<IDataTargetPublisherFactory>();
    private readonly IDataSourceConnector _connector = Substitute.For<IDataSourceConnector>();
    private readonly IDataTargetPublisher _publisher = Substitute.For<IDataTargetPublisher>();
    private readonly PartnerHealthChecker _checker;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public PartnerHealthCheckerTests()
    {
        _connectors.CanCreate(Arg.Any<DataSource>()).Returns(true);
        _connectors.Create(Arg.Any<DataSource>()).Returns(_connector);
        _publishers.CanCreate(Arg.Any<DataTarget>()).Returns(true);
        _publishers.Create(Arg.Any<DataTarget>()).Returns(_publisher);

        _connector.ConnectAsync(Arg.Any<CancellationToken>()).Returns(Result.Success());
        _connector.CheckHealthAsync(Arg.Any<CancellationToken>()).Returns(HealthCheckResult.Healthy("running"));
        _publisher.ConnectAsync(Arg.Any<CancellationToken>()).Returns(Result.Success());
        _publisher.CheckHealthAsync(Arg.Any<CancellationToken>()).Returns(HealthCheckResult.Healthy("answers"));

        _checker = new PartnerHealthChecker(
            Substitute.For<IServiceScopeFactory>(),
            new DataSourceConnectorProvider([_connectors]),
            new DataTargetPublisherProvider([_publishers]),
            TimeProvider.System,
            Options.Create(new PartnerHealthOptions { Timeout = TimeSpan.FromMilliseconds(100) }),
            NullLogger<PartnerHealthChecker>.Instance
        );
    }

    [Fact]
    public async Task Check_ReportsEachPartnerAndClosesTheConnectionsItOpened()
    {
        await _checker.CheckAsync([_source], [_target], Ct);

        PartnerHealth? source = _checker.Find(PartnerKind.DataSource, _source.Id.Value);
        PartnerHealth? target = _checker.Find(PartnerKind.DataTarget, _target.Id.Value);
        Assert.Equal(HealthStatus.Healthy, source?.Status);
        Assert.Equal("Line 1", source?.Name);
        Assert.Equal("running", source?.Description);
        Assert.Equal(HealthStatus.Healthy, target?.Status);
        Assert.NotNull(_checker.LastCheckedAt);
        await _connector.Received(1).DisposeAsync();
        await _publisher.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task Check_PartnerThatCannotConnect_IsUnhealthyWithTheReasonAndIsNotAsked()
    {
        _connector.ConnectAsync(Arg.Any<CancellationToken>()).Returns(Result.Unavailable("Connection refused."));

        await _checker.CheckAsync([_source], [], Ct);

        PartnerHealth? health = _checker.Find(PartnerKind.DataSource, _source.Id.Value);
        Assert.Equal(HealthStatus.Unhealthy, health?.Status);
        Assert.Equal("Connection refused.", health?.Description);
        await _connector.DidNotReceiveWithAnyArgs().CheckHealthAsync(default);
    }

    [Fact]
    public async Task Check_PartnerThatReportsAProblem_KeepsItsStatus()
    {
        _publisher.CheckHealthAsync(Arg.Any<CancellationToken>()).Returns(HealthCheckResult.Degraded("shutting down"));

        await _checker.CheckAsync([], [_target], Ct);

        Assert.Equal(HealthStatus.Degraded, _checker.Find(PartnerKind.DataTarget, _target.Id.Value)?.Status);
    }

    [Fact]
    public async Task Check_PartnerWithoutConnector_IsUnhealthy()
    {
        _publishers.CanCreate(Arg.Any<DataTarget>()).Returns(false);

        await _checker.CheckAsync([], [_target], Ct);

        PartnerHealth? health = _checker.Find(PartnerKind.DataTarget, _target.Id.Value);
        Assert.Equal(HealthStatus.Unhealthy, health?.Status);
        Assert.Contains("No publisher is registered", health?.Description);
    }

    [Fact]
    public async Task Check_PartnerThatDoesNotAnswerInTime_IsUnhealthy()
    {
        _connector
            .CheckHealthAsync(Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                await Task.Delay(Timeout.Infinite, call.Arg<CancellationToken>());
                return HealthCheckResult.Healthy();
            });

        await _checker.CheckAsync([_source], [], Ct);

        PartnerHealth? health = _checker.Find(PartnerKind.DataSource, _source.Id.Value);
        Assert.Equal(HealthStatus.Unhealthy, health?.Status);
        Assert.Contains("No answer within", health?.Description);
        await _connector.Received(1).DisposeAsync();
    }

    [Fact]
    public async Task Check_ForgetsPartnersThatNoLongerExist()
    {
        await _checker.CheckAsync([_source], [_target], Ct);

        await _checker.CheckAsync([_source], [], Ct);

        Assert.Null(_checker.Find(PartnerKind.DataTarget, _target.Id.Value));
        Assert.Single(_checker.Current);
    }

    [Fact]
    public async Task Check_RaisesChangedOncePerRound()
    {
        int changed = 0;
        _checker.Changed += () => changed++;

        await _checker.CheckAsync([_source], [_target], Ct);

        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task HealthCheck_WhenAllPartnersAreAvailable_IsHealthy()
    {
        await _checker.CheckAsync([_source], [_target], Ct);

        HealthCheckResult result = await new PartnersHealthCheck(_checker).CheckHealthAsync(
            new HealthCheckContext(),
            Ct
        );

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal(2, result.Data.Count);
    }

    [Fact]
    public async Task HealthCheck_WhenAPartnerIsUnavailable_IsDegradedNotUnhealthy()
    {
        _publisher.ConnectAsync(Arg.Any<CancellationToken>()).Returns(Result.Unavailable("down"));
        await _checker.CheckAsync([_source], [_target], Ct);

        HealthCheckResult result = await new PartnersHealthCheck(_checker).CheckHealthAsync(
            new HealthCheckContext(),
            Ct
        );

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Contains("1 of 2", result.Description);
    }
}

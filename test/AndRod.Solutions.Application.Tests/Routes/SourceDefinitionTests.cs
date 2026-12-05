using AndRod.Solutions.Application.Routes.Running;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using AndRod.Solutions.Domain.DataTargets;
using AndRod.Solutions.Domain.DataTargets.Mqtt;
using AndRod.Solutions.Domain.Routes;

namespace AndRod.Solutions.Application.Tests.Routes;

public sealed class SourceDefinitionTests
{
    private readonly OpcUaDataSource _s1 = OpcUaDataSource.Create("Source 1");
    private readonly OpcUaDataSource _s2 = OpcUaDataSource.Create("Source 2");
    private readonly OpcUaDataSource _s3 = OpcUaDataSource.Create("Source 3");
    private readonly MqttDataTarget _a = Target("Target A");
    private readonly MqttDataTarget _b = Target("Target B");

    [Fact]
    public void Group_TwoRoutesOfOneSourceSharingATarget_ListTheTargetOnce()
    {
        Route r1 = Route.Create("R1", [_s1.Id], [_a.Id]);
        Route r2 = Route.Create("R2", [_s1.Id], [_a.Id, _b.Id]);

        IReadOnlyList<SourceDefinition> result = SourceDefinition.Group([r1, r2], Sources(_s1), Targets(_a, _b));

        SourceDefinition definition = Assert.Single(result);
        Assert.Equal(_s1.Id, definition.Source.Id);
        Assert.Equal(new[] { _a.Id, _b.Id }.Order(), definition.Targets.Select(t => t.Id));
        Assert.Equal(["R1", "R2"], definition.RouteNames);
        Assert.Equal([r1.Id, r2.Id], definition.RouteIds);
    }

    [Fact]
    public void Group_RouteWithTwoSources_GivesEachSourceTheRoutesTargets()
    {
        Route r2 = Route.Create("R2", [_s2.Id, _s3.Id], [_a.Id, _b.Id]);

        IReadOnlyList<SourceDefinition> result = SourceDefinition.Group([r2], Sources(_s2, _s3), Targets(_a, _b));

        Assert.Equal(2, result.Count);
        Assert.All(result, d => Assert.Equal(new[] { _a.Id, _b.Id }.Order(), d.Targets.Select(t => t.Id)));
        Assert.Equivalent(new[] { _s2.Id, _s3.Id }, result.Select(d => d.Source.Id));
    }

    [Fact]
    public void Group_RouteWithMissingTarget_IsSkippedButTheSourcesOtherRoutesStay()
    {
        MqttDataTarget missing = Target("Missing");
        Route r1 = Route.Create("R1", [_s1.Id], [_a.Id]);
        Route r2 = Route.Create("R2", [_s1.Id], [missing.Id]);

        IReadOnlyList<SourceDefinition> result = SourceDefinition.Group([r1, r2], Sources(_s1), Targets(_a));

        SourceDefinition definition = Assert.Single(result);
        Assert.Equal([_a.Id], definition.Targets.Select(t => t.Id));
        Assert.Equal(["R1"], definition.RouteNames);
    }

    [Fact]
    public void Group_RouteWithMissingSource_IsSkipped()
    {
        Route r1 = Route.Create("R1", [_s1.Id, _s2.Id], [_a.Id]);

        IReadOnlyList<SourceDefinition> result = SourceDefinition.Group([r1], Sources(_s1), Targets(_a));

        Assert.Empty(result);
    }

    [Fact]
    public void Group_SourceInNoRoute_HasNoDefinition()
    {
        Route r1 = Route.Create("R1", [_s1.Id], [_a.Id]);

        IReadOnlyList<SourceDefinition> result = SourceDefinition.Group([r1], Sources(_s1, _s2), Targets(_a));

        Assert.Equal(_s1.Id, Assert.Single(result).Source.Id);
    }

    private static Dictionary<DataSourceId, DataSource> Sources(params DataSource[] sources) =>
        sources.ToDictionary(s => s.Id);

    private static Dictionary<DataTargetId, DataTarget> Targets(params DataTarget[] targets) =>
        targets.ToDictionary(t => t.Id);

    private static MqttDataTarget Target(string name) =>
        MqttDataTarget.Create(
            name,
            MqttDataTargetConfiguration.Create(new Uri("mqtt://localhost"), [MqttTopicLevel.Literal("plant")])
        );
}

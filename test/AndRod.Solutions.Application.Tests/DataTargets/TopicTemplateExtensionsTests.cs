using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Application.DataTargets;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataTargets;

namespace AndRod.Solutions.Application.Tests.DataTargets;

public class TopicTemplateExtensionsTests
{
    private static readonly DataPoint DataPoint = new(
        DataSourceId.New(),
        DataSourceVariableId.New(),
        "ns=2;s=Line1/Temp",
        73.4,
        DateTimeOffset.UnixEpoch,
        DateTimeOffset.UnixEpoch,
        DataQuality.Good
    );

    [Fact]
    public void Render_FillsInDataPointValues()
    {
        string topic = TopicTemplate
            .Parse("plant/{sourceId}/{variableId}/{path}")
            .Render(DataPoint, v => v);

        Assert.Equal(
            $"plant/{DataPoint.SourceId.Value}/{DataPoint.VariableId.Value}/ns=2;s=Line1/Temp",
            topic
        );
    }

    [Fact]
    public void Render_EscapesValuesButNotTheTemplate()
    {
        string topic = TopicTemplate.Parse("plant/{path}").Render(DataPoint, v => v.Replace('/', '_'));

        Assert.Equal("plant/ns=2;s=Line1_Temp", topic);
    }
}

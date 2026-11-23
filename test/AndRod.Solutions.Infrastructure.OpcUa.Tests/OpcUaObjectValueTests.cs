using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.Tests;

public class OpcUaObjectValueTests
{
    private static readonly OpcUaDataSource Source = OpcUaDataSource.Create("Boiler house");
    private static readonly DateTimeOffset ReceivedAt = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);
    private static readonly IServiceMessageContext MessageContext = ServiceMessageContext.CreateEmpty(null!);
    private static readonly OpcUaDataSourceVariable Boiler = OpcUaDataSourceVariable.Create("ns=3;s=Boiler");

    private static OpcUaObjectMember Member(params string[] path) =>
        new(path, new NodeId($"Boiler.{string.Join('.', path)}", 3));

    private static DataValue Good(Variant value, DateTime sourceTimestamp) =>
        new(value, StatusCodes.Good, sourceTimestamp, sourceTimestamp);

    private static Dictionary<string, object?> ValueOf(DataPoint dataPoint) =>
        Assert.IsType<Dictionary<string, object?>>(dataPoint.Value);

    [Fact]
    public void ToDataPoint_NestedMembers_BuildsNestedStructure()
    {
        DateTime at = new(2026, 11, 19, 11, 0, 0, DateTimeKind.Utc);
        OpcUaObjectValue value = new(Boiler, [Member("Pressure"), Member("Motor", "Running"), Member("Motor", "Speed")]);
        value.SetValue(0, Good(100065.0, at));
        value.SetValue(1, Good(true, at));
        value.SetValue(2, Good(1200, at));

        DataPoint dataPoint = value.ToDataPoint(Source, ReceivedAt, MessageContext);

        Assert.Equal(Source.Id, dataPoint.SourceId);
        Assert.Equal("Boiler house", dataPoint.SourceName);
        Assert.Equal(Boiler.Id, dataPoint.VariableId);
        Assert.Equal("Boiler", dataPoint.VariableName);
        Assert.Equal("ns=3;s=Boiler", dataPoint.Path);
        Assert.Equal(DataQuality.Good, dataPoint.Quality);
        Dictionary<string, object?> root = ValueOf(dataPoint);
        Assert.Equal(["Pressure", "Motor"], root.Keys);
        Assert.Equal(100065.0, root["Pressure"]);
        Dictionary<string, object?> motor = Assert.IsType<Dictionary<string, object?>>(root["Motor"]);
        Assert.Equal(true, motor["Running"]);
        Assert.Equal(1200, motor["Speed"]);
    }

    [Fact]
    public void ToDataPoint_MemberWithoutValue_IsNullAndUncertain()
    {
        OpcUaObjectValue value = new(Boiler, [Member("Pressure"), Member("HeaterState")]);
        value.SetValue(0, Good(100065.0, DateTime.UtcNow));

        DataPoint dataPoint = value.ToDataPoint(Source, ReceivedAt, MessageContext);

        Assert.Null(ValueOf(dataPoint)["HeaterState"]);
        Assert.Equal(DataQuality.Uncertain, dataPoint.Quality);
    }

    [Fact]
    public void ToDataPoint_BadMember_MakesObjectBad()
    {
        OpcUaObjectValue value = new(Boiler, [Member("Pressure"), Member("HeaterState")]);
        value.SetValue(0, Good(100065.0, DateTime.UtcNow));
        value.SetValue(1, DataValue.FromStatusCode(StatusCodes.BadSensorFailure));

        Assert.Equal(DataQuality.Bad, value.ToDataPoint(Source, ReceivedAt, MessageContext).Quality);
    }

    [Fact]
    public void ToDataPoint_SourceTimestamp_IsTheMostRecentMemberValue()
    {
        DateTime older = new(2026, 11, 19, 10, 0, 0, DateTimeKind.Utc);
        DateTime newer = new(2026, 11, 19, 11, 30, 0, DateTimeKind.Utc);
        OpcUaObjectValue value = new(Boiler, [Member("Pressure"), Member("HeaterState")]);
        value.SetValue(0, Good(100065.0, newer));
        value.SetValue(1, Good(1, older));

        DataPoint dataPoint = value.ToDataPoint(Source, ReceivedAt, MessageContext);

        Assert.Equal(new DateTimeOffset(newer), dataPoint.SourceTimestamp);
        Assert.Equal(ReceivedAt, dataPoint.ReceivedTimestamp);
    }

    [Fact]
    public void ToDataPoint_NoValuesYet_UsesReceivedTime()
    {
        OpcUaObjectValue value = new(Boiler, [Member("Pressure")]);

        Assert.Equal(ReceivedAt, value.ToDataPoint(Source, ReceivedAt, MessageContext).SourceTimestamp);
    }

    [Fact]
    public void ToDataPoint_NoMembers_IsEmptyStructure()
    {
        OpcUaObjectValue value = new(Boiler, []);

        DataPoint dataPoint = value.ToDataPoint(Source, ReceivedAt, MessageContext);

        Assert.Empty(ValueOf(dataPoint));
        Assert.Equal(DataQuality.Good, dataPoint.Quality);
    }

    [Fact]
    public void ToDataPoint_SetValueAgain_UsesLatestValue()
    {
        OpcUaObjectValue value = new(Boiler, [Member("Pressure")]);
        value.SetValue(0, Good(1.0, DateTime.UtcNow));
        value.SetValue(0, Good(2.0, DateTime.UtcNow));

        Assert.Equal(2.0, ValueOf(value.ToDataPoint(Source, ReceivedAt, MessageContext))["Pressure"]);
    }

    [Fact]
    public void ToDataPoint_VariableAndObjectWithSameName_KeepsTheVariable()
    {
        // A variable "Motor" with a value, and an object "Motor" with a variable "Speed" (different namespaces).
        OpcUaObjectValue value = new(Boiler, [Member("Motor"), Member("Motor", "Speed")]);
        value.SetValue(0, Good("on", DateTime.UtcNow));
        value.SetValue(1, Good(1200, DateTime.UtcNow));

        Assert.Equal("on", ValueOf(value.ToDataPoint(Source, ReceivedAt, MessageContext))["Motor"]);
    }
}

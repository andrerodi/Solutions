using System.Text.Json;
using System.Xml;
using AndRod.Solutions.Application.DataPoints;
using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Domain.DataSources.OpcUa;
using Opc.Ua;
using Opc.Ua.Encoders;

namespace AndRod.Solutions.Infrastructure.OpcUa.Tests;

public class OpcUaDataPointMapperTests
{
    // Severity is encoded in the top two bits of an OPC UA status code (OPC 10000-4, §7.39).
    private const uint GOOD = 0x00000000;
    private const uint UNCERTAIN = 0x40000000;
    private const uint BAD = 0x80000000;

    private static readonly DateTimeOffset SourceTime = new(2026, 11, 18, 10, 42, 1, TimeSpan.Zero);
    private static readonly DateTimeOffset ServerTime = new(2026, 11, 18, 10, 42, 2, TimeSpan.Zero);
    private static readonly DateTimeOffset ReceivedAt = new(2026, 11, 18, 10, 42, 3, TimeSpan.Zero);

    private readonly OpcUaDataSourceVariable _variable = OpcUaDataSourceVariable.Create(
        "ns=2;s=Machine1.Temperature",
        "Temperature"
    );
    private readonly OpcUaDataSource _source = OpcUaDataSource.Create("Press-01");
    private readonly ServiceMessageContext _messageContext = ServiceMessageContext.CreateEmpty(
        DefaultTelemetry.Create(_ => { })
    );

    [Theory]
    [InlineData(GOOD, DataQuality.Good)]
    [InlineData(UNCERTAIN, DataQuality.Uncertain)]
    [InlineData(BAD, DataQuality.Bad)]
    public void ToQuality_MapsStatusCodeSeverity(uint statusCode, DataQuality expected)
    {
        Assert.Equal(expected, OpcUaDataPointMapper.ToQuality(new StatusCode(statusCode)));
    }

    [Fact]
    public void ToDataPoint_MapsValueVariableAndTimestamps()
    {
        var dataValue = new DataValue(new Variant(73.4), new StatusCode(GOOD), SourceTime, ServerTime);

        DataPoint dataPoint = OpcUaDataPointMapper.ToDataPoint(
            _source,
            _variable,
            dataValue,
            ReceivedAt,
            _messageContext
        );

        Assert.Equal(_source.Id, dataPoint.SourceId);
        Assert.Equal("Press-01", dataPoint.SourceName);
        Assert.Equal(_variable.Id, dataPoint.VariableId);
        Assert.Equal("Temperature", dataPoint.VariableName);
        Assert.Equal(_variable.Path, dataPoint.Path);
        Assert.Equal(73.4, dataPoint.Value);
        Assert.Equal(SourceTime, dataPoint.SourceTimestamp);
        Assert.Equal(ReceivedAt, dataPoint.ReceivedTimestamp);
        Assert.Equal(DataQuality.Good, dataPoint.Quality);
    }

    [Fact]
    public void ToDataPoint_ArrayValue_IsPlainArray()
    {
        var dataValue = new DataValue(Variant.From(new[] { 1.0, 2.0 }), new StatusCode(GOOD), SourceTime);

        DataPoint dataPoint = OpcUaDataPointMapper.ToDataPoint(
            _source,
            _variable,
            dataValue,
            ReceivedAt,
            _messageContext
        );

        Assert.Equal(new[] { 1.0, 2.0 }, Assert.IsType<double[]>(dataPoint.Value));
    }

    [Fact]
    public void ToDataPoint_WithoutSourceTimestamp_FallsBackToServerTimestamp()
    {
        var dataValue = new DataValue(new Variant(73.4), new StatusCode(GOOD), default, ServerTime);

        DataPoint dataPoint = OpcUaDataPointMapper.ToDataPoint(
            _source,
            _variable,
            dataValue,
            ReceivedAt,
            _messageContext
        );

        Assert.Equal(ServerTime, dataPoint.SourceTimestamp);
    }

    [Fact]
    public void ToDataPoint_WithoutTimestamps_FallsBackToReceivedAt()
    {
        var dataValue = new DataValue(new Variant(73.4), new StatusCode(BAD));

        DataPoint dataPoint = OpcUaDataPointMapper.ToDataPoint(
            _source,
            _variable,
            dataValue,
            ReceivedAt,
            _messageContext
        );

        Assert.Equal(ReceivedAt, dataPoint.SourceTimestamp);
        Assert.Equal(DataQuality.Bad, dataPoint.Quality);
    }

    [Fact]
    public void ToDataPoint_StructureValue_IsDictionaryOfFields()
    {
        var dataValue = new DataValue(
            new Variant(new ExtensionObject(Machine("M1", Position(1.5, 2.5)))),
            new StatusCode(GOOD),
            SourceTime
        );

        DataPoint dataPoint = OpcUaDataPointMapper.ToDataPoint(
            _source,
            _variable,
            dataValue,
            ReceivedAt,
            _messageContext
        );

        var fields = Assert.IsType<Dictionary<string, object?>>(dataPoint.Value);
        Assert.Equal("M1", fields["Name"]);
        var position = Assert.IsType<Dictionary<string, object?>>(fields["Position"]);
        Assert.Equal(1.5, position["X"]);
        Assert.Equal(2.5, position["Y"]);
        Assert.Null(fields["Note"]);
    }

    [Fact]
    public void ToDataPoint_StructureArrayValue_IsArrayOfDictionaries()
    {
        var dataValue = new DataValue(
            Variant.From(new[] { new ExtensionObject(Position(1, 2)), new ExtensionObject(Position(3, 4)) }),
            new StatusCode(GOOD),
            SourceTime
        );

        DataPoint dataPoint = OpcUaDataPointMapper.ToDataPoint(
            _source,
            _variable,
            dataValue,
            ReceivedAt,
            _messageContext
        );

        object?[] items = Assert.IsType<object?[]>(dataPoint.Value);
        Assert.Collection(
            items,
            item => Assert.Equal(1.0, Assert.IsType<Dictionary<string, object?>>(item)["X"]),
            item => Assert.Equal(3.0, Assert.IsType<Dictionary<string, object?>>(item)["X"])
        );
    }

    [Fact]
    public void ToDataPoint_StandardStructure_IsJson()
    {
        var extensionObject = new ExtensionObject(new Opc.Ua.Range(100, 0));
        var dataValue = new DataValue(new Variant(extensionObject), new StatusCode(GOOD), SourceTime);

        DataPoint dataPoint = OpcUaDataPointMapper.ToDataPoint(
            _source,
            _variable,
            dataValue,
            ReceivedAt,
            _messageContext
        );

        JsonElement json = Assert.IsType<JsonElement>(dataPoint.Value);
        Assert.Equal(0, json.GetProperty("Low").GetDouble());
        Assert.Equal(100, json.GetProperty("High").GetDouble());
    }

    // Stand-ins for the types the complex type system builds from the server's type definitions.
    private static Structure Position(double x, double y)
    {
        Structure position = Structure(
            "Position",
            ("X", BuiltInType.Double, DataTypeIds.Double, false),
            ("Y", BuiltInType.Double, DataTypeIds.Double, false)
        );
        position["X"] = new Variant(x);
        position["Y"] = new Variant(y);

        return position;
    }

    private static Structure Machine(string name, Structure position)
    {
        Structure machine = Structure(
            "Machine",
            ("Name", BuiltInType.String, DataTypeIds.String, false),
            ("Position", BuiltInType.ExtensionObject, DataTypeIds.Structure, false),
            ("Note", BuiltInType.String, DataTypeIds.String, true)
        );
        machine["Name"] = new Variant(name);
        machine["Position"] = new Variant(new ExtensionObject(position));

        return machine;
    }

    private static Structure Structure(
        string name,
        params (string Name, BuiltInType Type, NodeId DataType, bool IsOptional)[] fields
    )
    {
        bool hasOptionalFields = fields.Any(f => f.IsOptional);
        var definition = new StructureDefinition
        {
            StructureType = hasOptionalFields ? StructureType.StructureWithOptionalFields : StructureType.Structure,
            BaseDataType = DataTypeIds.Structure,
            Fields =
            [
                .. fields.Select(f => new StructureField
                {
                    Name = f.Name,
                    DataType = f.DataType,
                    ValueRank = ValueRanks.Scalar,
                    IsOptional = f.IsOptional,
                }),
            ],
        };
        Dictionary<string, BuiltInType> fieldTypes = fields.ToDictionary(f => f.Name, f => f.Type);
        var xmlName = new XmlQualifiedName(name, "urn:test");
        var typeId = new ExpandedNodeId(name, 2);

        return hasOptionalFields
            ? new StructureWithOptionalFields(xmlName, typeId, typeId, typeId, definition, fieldTypes)
            : new Structure(xmlName, typeId, typeId, typeId, definition, fieldTypes);
    }
}

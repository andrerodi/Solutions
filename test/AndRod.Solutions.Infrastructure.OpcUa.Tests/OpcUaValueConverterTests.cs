using System.Text.Json;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.Tests;

public class OpcUaValueConverterTests
{
    private static readonly DateTime Timestamp = new(2026, 11, 18, 10, 42, 1, DateTimeKind.Utc);

    private readonly ServiceMessageContext _messageContext = ServiceMessageContext.CreateEmpty(
        DefaultTelemetry.Create(_ => { })
    );

    [Fact]
    public void Primitives_StayAsTheyAre()
    {
        Assert.Equal(true, Convert(new Variant(true)));
        Assert.Equal((sbyte)-1, Convert(new Variant((sbyte)-1)));
        Assert.Equal(5UL, Convert(new Variant(5UL)));
        Assert.Equal(1.5f, Convert(new Variant(1.5f)));
        Assert.Equal("Running", Convert(new Variant("Running")));
        Assert.Equal(new byte[] { 1, 2 }, Convert(new Variant(new byte[] { 1, 2 })));
    }

    [Fact]
    public void NullValue_IsNull()
    {
        Assert.Null(Convert(Variant.Null));
    }

    [Fact]
    public void DateTime_IsUtcDateTime()
    {
        DateTime value = Assert.IsType<DateTime>(Convert(new Variant((DateTimeUtc)Timestamp)));

        Assert.Equal(Timestamp, value);
        Assert.Equal(DateTimeKind.Utc, value.Kind);
    }

    [Fact]
    public void Guid_IsGuid()
    {
        Guid guid = Guid.NewGuid();

        Assert.Equal(guid, Convert(new Variant((Uuid)guid)));
    }

    [Fact]
    public void IdentifiersAndText_AreStrings()
    {
        Assert.Equal("ns=2;s=Machine1", Convert(new Variant(new NodeId("Machine1", 2))));
        Assert.Equal("ns=2;s=Machine1", Convert(new Variant(new ExpandedNodeId("Machine1", 2))));
        Assert.Equal("2:Machine1", Convert(new Variant(new QualifiedName("Machine1", 2))));
        Assert.Equal("Hello", Convert(new Variant(new LocalizedText("en", "Hello"))));
    }

    [Fact]
    public void StatusCode_IsNumericCode()
    {
        Assert.Equal(0x80000000u, Convert(new Variant(new StatusCode(0x80000000))));
    }

    [Fact]
    public void PlainArray_StaysTypedArray()
    {
        Assert.Equal(new[] { "a", "b" }, Assert.IsType<string[]>(Convert(Variant.From(new[] { "a", "b" }))));
    }

    [Fact]
    public void ArrayOfOpcUaTypes_IsArrayOfPlainValues()
    {
        object? value = Convert(Variant.From(new[] { new LocalizedText("a"), new LocalizedText("b") }));

        Assert.Equal(new object?[] { "a", "b" }, Assert.IsType<object?[]>(value));
    }

    [Fact]
    public void DateTimeArray_IsArrayOfDateTimes()
    {
        object? value = Convert(Variant.From(new[] { (DateTimeUtc)Timestamp }));

        Assert.Equal(new object?[] { Timestamp }, Assert.IsType<object?[]>(value));
    }

    [Fact]
    public void VariantArray_IsArrayOfPlainValues()
    {
        object? value = Convert(Variant.From(new[] { new Variant(1), new Variant(new LocalizedText("x")) }));

        Assert.Equal(new object?[] { 1, "x" }, Assert.IsType<object?[]>(value));
    }

    [Fact]
    public void Matrix_IsNestedArrays()
    {
        MatrixOf<int> matrix = new[,]
        {
            { 1, 2, 3 },
            { 4, 5, 6 },
        };

        object?[] rows = Assert.IsType<object?[]>(Convert(Variant.From(matrix)));

        Assert.Equal(2, rows.Length);
        Assert.Equal(new object?[] { 1, 2, 3 }, Assert.IsType<object?[]>(rows[0]));
        Assert.Equal(new object?[] { 4, 5, 6 }, Assert.IsType<object?[]>(rows[1]));
    }

    [Fact]
    public void DataValue_IsDictionary()
    {
        var dataValue = new DataValue(new Variant(73.4), new StatusCode(0), (DateTimeUtc)Timestamp);

        var fields = Assert.IsType<Dictionary<string, object?>>(Convert(new Variant(dataValue)));

        Assert.Equal(73.4, fields["Value"]);
        Assert.Equal(0u, fields["StatusCode"]);
        Assert.Equal(Timestamp, fields["SourceTimestamp"]);
        Assert.Null(fields["ServerTimestamp"]);
    }

    [Fact]
    public void StandardStructure_IsJson()
    {
        var argument = new Argument("Speed", DataTypeIds.Double, ValueRanks.Scalar, "rpm");

        JsonElement json = Assert.IsType<JsonElement>(Convert(new Variant(new ExtensionObject(argument))));

        Assert.Equal("Speed", json.GetProperty("Name").GetString());
        Assert.Equal("rpm", json.GetProperty("Description").GetProperty("Text").GetString());
    }

    [Fact]
    public void UndecodableStructure_IsJsonWithRawBody()
    {
        var extensionObject = new ExtensionObject(
            new ExpandedNodeId("Unknown", 2),
            new ByteString(new byte[] { 1, 2, 3 })
        );

        JsonElement json = Assert.IsType<JsonElement>(Convert(new Variant(extensionObject)));

        Assert.Equal(JsonValueKind.Object, json.ValueKind);
    }

    [Theory]
    [MemberData(nameof(AllKindsOfValues))]
    public void Result_ContainsNoOpcUaTypes_AndSerializesToJson(Variant value)
    {
        object? result = Convert(value);

        AssertNoOpcUaTypes(result);
        JsonSerializer.Serialize(result);
    }

    public static TheoryData<Variant> AllKindsOfValues() =>
        new(
            new Variant(73.4),
            new Variant((DateTimeUtc)Timestamp),
            new Variant((Uuid)Guid.NewGuid()),
            new Variant(new NodeId("A", 2)),
            new Variant(new QualifiedName("A", 2)),
            new Variant(new LocalizedText("A")),
            new Variant(new StatusCode(0x80000000)),
            new Variant(new DataValue(new Variant(new LocalizedText("A")))),
            new Variant(new ExtensionObject(new Opc.Ua.Range(1, 0))),
            Variant.From(
                (MatrixOf<int>)
                    new[,]
                    {
                        { 1, 2 },
                        { 3, 4 },
                    }
            ),
            Variant.From(new[] { new NodeId("A", 2) }),
            Variant.From(new[] { new Variant(new QualifiedName("A", 2)) })
        );

    private object? Convert(Variant value)
    {
        return OpcUaValueConverter.ToPlainValue(value, _messageContext);
    }

    private static void AssertNoOpcUaTypes(object? value)
    {
        switch (value)
        {
            case null:
                return;
            case Dictionary<string, object?> fields:
                foreach (object? field in fields.Values)
                {
                    AssertNoOpcUaTypes(field);
                }

                return;
            case object?[] items:
                foreach (object? item in items)
                {
                    AssertNoOpcUaTypes(item);
                }

                return;
            default:
                Assert.False(
                    value.GetType().Namespace?.StartsWith("Opc.Ua", StringComparison.Ordinal),
                    $"{value.GetType()} is an OPC UA type."
                );
                return;
        }
    }
}

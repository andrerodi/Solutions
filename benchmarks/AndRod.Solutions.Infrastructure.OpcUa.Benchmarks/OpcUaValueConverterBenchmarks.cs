using System.Xml;
using BenchmarkDotNet.Attributes;
using Opc.Ua;
using Opc.Ua.Encoders;

namespace AndRod.Solutions.Infrastructure.OpcUa.Benchmarks;

/// <summary>
/// Measures converting OPC UA values to plain .NET values, which happens for every value a data source receives.
/// </summary>
/// <remarks>
/// Custom structures are the main case. Baseline on a typical machine (Nov 2026): ~1.15 µs and 1,296 B per
/// <see cref="CustomStructure"/>.
/// </remarks>
[MemoryDiagnoser]
public class OpcUaValueConverterBenchmarks
{
    private IServiceMessageContext _messageContext = null!;
    private Variant _scalar;
    private Variant _customStructure;
    private Variant _customStructureArray;
    private Variant _standardStructure;

    [GlobalSetup]
    public void Setup()
    {
        _messageContext = ServiceMessageContext.CreateEmpty(DefaultTelemetry.Create(_ => { }));
        _scalar = new Variant(73.4);
        _customStructure = new Variant(new ExtensionObject(Machine()));
        _customStructureArray = Variant.From(
            Enumerable.Range(0, 10).Select(_ => new ExtensionObject(Machine())).ToArray()
        );
        _standardStructure = new Variant(new ExtensionObject(new Opc.Ua.Range(100, 0)));
    }

    [Benchmark]
    public object? Scalar() => OpcUaValueConverter.ToPlainValue(_scalar, _messageContext);

    /// <summary>A typical PLC structure: 12 scalar fields and a nested structure with 3 fields.</summary>
    [Benchmark(Baseline = true)]
    public object? CustomStructure() => OpcUaValueConverter.ToPlainValue(_customStructure, _messageContext);

    [Benchmark]
    public object? CustomStructureArrayOf10() =>
        OpcUaValueConverter.ToPlainValue(_customStructureArray, _messageContext);

    [Benchmark]
    public object? StandardStructure() => OpcUaValueConverter.ToPlainValue(_standardStructure, _messageContext);

    // Stand-ins for the types the complex type system builds from the server's type definitions.
    private static Structure Machine()
    {
        List<(string Name, BuiltInType Type, NodeId DataType)> fields = [];

        for (int i = 0; i < 4; i++)
        {
            fields.Add(($"Double{i}", BuiltInType.Double, DataTypeIds.Double));
            fields.Add(($"Int{i}", BuiltInType.Int32, DataTypeIds.Int32));
        }

        fields.Add(("Running", BuiltInType.Boolean, DataTypeIds.Boolean));
        fields.Add(("Faulted", BuiltInType.Boolean, DataTypeIds.Boolean));
        fields.Add(("Name", BuiltInType.String, DataTypeIds.String));
        fields.Add(("Timestamp", BuiltInType.DateTime, DataTypeIds.DateTime));
        fields.Add(("Position", BuiltInType.ExtensionObject, DataTypeIds.Structure));

        Structure machine = Structure("Machine", [.. fields]);

        for (int i = 0; i < 4; i++)
        {
            machine[$"Double{i}"] = new Variant(i * 1.1);
            machine[$"Int{i}"] = new Variant(i);
        }

        machine["Running"] = new Variant(true);
        machine["Faulted"] = new Variant(false);
        machine["Name"] = new Variant("Machine1");
        machine["Timestamp"] = new Variant((DateTimeUtc)new DateTime(2026, 11, 18, 10, 42, 1, DateTimeKind.Utc));
        machine["Position"] = new Variant(new ExtensionObject(Position()));

        return machine;
    }

    private static Structure Position()
    {
        Structure position = Structure(
            "Position",
            ("X", BuiltInType.Double, DataTypeIds.Double),
            ("Y", BuiltInType.Double, DataTypeIds.Double),
            ("Z", BuiltInType.Double, DataTypeIds.Double)
        );
        position["X"] = new Variant(1.5);
        position["Y"] = new Variant(2.5);
        position["Z"] = new Variant(3.5);

        return position;
    }

    private static Structure Structure(string name, params (string Name, BuiltInType Type, NodeId DataType)[] fields)
    {
        var definition = new StructureDefinition
        {
            StructureType = StructureType.Structure,
            BaseDataType = DataTypeIds.Structure,
            Fields =
            [
                .. fields.Select(f => new StructureField
                {
                    Name = f.Name,
                    DataType = f.DataType,
                    ValueRank = ValueRanks.Scalar,
                }),
            ],
        };
        var typeId = new ExpandedNodeId(name, 2);

        return new Structure(
            new XmlQualifiedName(name, "urn:benchmark"),
            typeId,
            typeId,
            typeId,
            definition,
            fields.ToDictionary(f => f.Name, f => f.Type)
        );
    }
}

using AndRod.Solutions.Infrastructure.OpcUa.Sessions;
using Opc.Ua;

namespace AndRod.Solutions.Infrastructure.OpcUa.Tests.Sessions;

public class ServerModelSnapshotTests
{
    private static readonly string[] Namespaces = ["http://opcfoundation.org/UA/", "urn:plc1", "urn:plc1:types"];
    private static readonly NodeId MachineState = new(3001u, 2);
    private static readonly NodeId Recipe = new(3002u, 2);

    private static StructureDefinition Structure(params (string Name, NodeId DataType)[] fields)
    {
        return new StructureDefinition
        {
            BaseDataType = DataTypeIds.Structure,
            StructureType = StructureType.Structure,
            Fields =
            [
                .. fields.Select(f => new StructureField
                {
                    Name = f.Name,
                    DataType = f.DataType,
                    ValueRank = -1,
                }),
            ],
        };
    }

    private static ServerModelSnapshot Snapshot(
        string[] namespaces,
        params (NodeId Id, IEncodeable? Definition)[] types
    )
    {
        return new ServerModelSnapshot(namespaces, types.ToDictionary(t => t.Id, t => t.Definition));
    }

    [Fact]
    public void FindDifference_SameModel_IsNull()
    {
        ServerModelSnapshot before = Snapshot(Namespaces, (MachineState, Structure(("Speed", DataTypeIds.Double))));
        ServerModelSnapshot after = Snapshot([.. Namespaces], (MachineState, Structure(("Speed", DataTypeIds.Double))));

        Assert.Null(before.FindDifference(after));
    }

    [Fact]
    public void FindDifference_NamespaceTableChanged_ReportsIt()
    {
        ServerModelSnapshot before = Snapshot(Namespaces);
        ServerModelSnapshot after = Snapshot(["http://opcfoundation.org/UA/", "urn:plc1:types", "urn:plc1"]);

        Assert.Contains("namespace", before.FindDifference(after));
    }

    [Fact]
    public void FindDifference_FieldTypeChanged_ReportsIt()
    {
        ServerModelSnapshot before = Snapshot(Namespaces, (MachineState, Structure(("Speed", DataTypeIds.Double))));
        ServerModelSnapshot after = Snapshot(Namespaces, (MachineState, Structure(("Speed", DataTypeIds.Float))));

        Assert.Contains("changed", before.FindDifference(after));
    }

    [Fact]
    public void FindDifference_FieldAdded_ReportsIt()
    {
        ServerModelSnapshot before = Snapshot(Namespaces, (MachineState, Structure(("Speed", DataTypeIds.Double))));
        ServerModelSnapshot after = Snapshot(
            Namespaces,
            (MachineState, Structure(("Speed", DataTypeIds.Double), ("Torque", DataTypeIds.Double)))
        );

        Assert.Contains("changed", before.FindDifference(after));
    }

    [Fact]
    public void FindDifference_DataTypeRemoved_ReportsIt()
    {
        ServerModelSnapshot before = Snapshot(Namespaces, (MachineState, Structure(("Speed", DataTypeIds.Double))));
        ServerModelSnapshot after = Snapshot(Namespaces, (MachineState, null));

        Assert.Contains("no longer exists", before.FindDifference(after));
    }

    [Fact]
    public void FindDifference_DefinitionUnknownAtConnect_ReportsIt()
    {
        ServerModelSnapshot before = Snapshot(Namespaces, (MachineState, null));
        ServerModelSnapshot after = Snapshot(Namespaces, (MachineState, Structure(("Speed", DataTypeIds.Double))));

        Assert.Contains("cannot be compared", before.FindDifference(after));
    }

    [Fact]
    public void FindDifference_DataTypeAddedOnServer_IsNull()
    {
        ServerModelSnapshot before = Snapshot(Namespaces, (MachineState, Structure(("Speed", DataTypeIds.Double))));
        ServerModelSnapshot after = Snapshot(
            Namespaces,
            (MachineState, Structure(("Speed", DataTypeIds.Double))),
            (Recipe, Structure(("Name", DataTypeIds.String)))
        );

        Assert.Null(before.FindDifference(after));
    }
}

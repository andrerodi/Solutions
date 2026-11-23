using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Plc;

public class S7PlusSymbolTreeTests
{
    private static VarInfo Var(string name, uint softdatatype = Softdatatype.S7COMMP_SOFTDATATYPE_REAL, uint arrayElements = 0) =>
        new() { Name = name, Softdatatype = softdatatype, ArrayElementCount = arrayElements };

    [Fact]
    public void Build_DataBlockWithStructure_ObjectsAndVariables()
    {
        DataSourceBrowseResult result = S7PlusSymbolTree.Build(
            [Var("DB1.Motor.Speed"), Var("DB1.Motor.On", Softdatatype.S7COMMP_SOFTDATATYPE_BBOOL), Var("DB1.Count", Softdatatype.S7COMMP_SOFTDATATYPE_INT)],
            maxNodes: 100
        );

        Assert.False(result.IsTruncated);
        DataSourceNode db = Assert.Single(result.Nodes);
        Assert.Equal(new DataSourceNode("DB1", "DB1", DataSourceNodeKind.Object, null, true, db.Children), db);
        Assert.Equal(["Motor", "Count"], db.Children.Select(child => child.Name));

        DataSourceNode motor = db.Children[0];
        Assert.Equal(DataSourceNodeKind.Object, motor.Kind);
        Assert.Equal("DB1.Motor", motor.Path);
        Assert.True(motor.IsSelectable);
        Assert.Equal(
            [("DB1.Motor.Speed", "Speed", "Real"), ("DB1.Motor.On", "On", "Bool")],
            motor.Children.Select(leaf => (leaf.Path, leaf.Name, leaf.DataType!))
        );
        Assert.All(motor.Children, leaf => Assert.Equal(DataSourceNodeKind.Variable, leaf.Kind));
        Assert.All(motor.Children, leaf => Assert.True(leaf.IsSelectable));
        Assert.Equal("Int", db.Children[1].DataType);
    }

    [Fact]
    public void Build_ArrayOfStructures_ArrayNodeWithElementNodes()
    {
        DataSourceBrowseResult result = S7PlusSymbolTree.Build(
            [Var("DB1.Steps[0].Name"), Var("DB1.Steps[0].Time"), Var("DB1.Steps[1].Name")],
            maxNodes: 100
        );

        DataSourceNode steps = Assert.Single(Assert.Single(result.Nodes).Children);
        Assert.Equal(("DB1.Steps", "Steps", DataSourceNodeKind.Object), (steps.Path, steps.Name, steps.Kind));
        Assert.Equal(["DB1.Steps[0]", "DB1.Steps[1]"], steps.Children.Select(element => element.Path));
        Assert.Equal(["Steps[0]", "Steps[1]"], steps.Children.Select(element => element.Name));
        Assert.Equal(["DB1.Steps[0].Name", "DB1.Steps[0].Time"], steps.Children[0].Children.Select(leaf => leaf.Path));
    }

    [Fact]
    public void Build_PrimitiveArray_OneVariableWithArrayType()
    {
        DataSourceBrowseResult result = S7PlusSymbolTree.Build([Var("DB1.Values", arrayElements: 10)], maxNodes: 100);

        DataSourceNode values = Assert.Single(Assert.Single(result.Nodes).Children);
        Assert.Equal(DataSourceNodeKind.Variable, values.Kind);
        Assert.Equal("Real[]", values.DataType);
        Assert.Empty(values.Children);
    }

    [Fact]
    public void Build_QuotedDataBlockNameWithDots_IsOneSegment()
    {
        DataSourceBrowseResult result = S7PlusSymbolTree.Build([Var("\"SC.GC.db\".Value")], maxNodes: 100);

        DataSourceNode db = Assert.Single(result.Nodes);
        Assert.Equal(("\"SC.GC.db\"", "SC.GC.db"), (db.Path, db.Name));
        Assert.Equal("\"SC.GC.db\".Value", Assert.Single(db.Children).Path);
    }

    [Fact]
    public void Build_MoreNodesThanMax_TruncatedAtMax()
    {
        // DB1, DB1.A, DB1.B, DB2, DB2.C = 5 nodes.
        DataSourceBrowseResult result = S7PlusSymbolTree.Build(
            [Var("DB1.A"), Var("DB1.B"), Var("DB2.C")],
            maxNodes: 3
        );

        Assert.True(result.IsTruncated);
        DataSourceNode db = Assert.Single(result.Nodes);
        Assert.Equal(["A", "B"], db.Children.Select(child => child.Name));
    }

    [Fact]
    public void Build_ExactlyMaxNodes_NotTruncated()
    {
        DataSourceBrowseResult result = S7PlusSymbolTree.Build([Var("DB1.A"), Var("DB1.B")], maxNodes: 3);

        Assert.False(result.IsTruncated);
    }
}

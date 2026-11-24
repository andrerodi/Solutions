using AndRod.Solutions.Application.DataSources;
using AndRod.Solutions.Infrastructure.S7Plus.Plc;
using S7CommPlusDriver;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Plc;

public class S7PlusSymbolTreeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static S7CommPlusBrowseNode Block(string name, string symbolPath) =>
        new()
        {
            Name = name,
            SymbolPath = symbolPath,
            IsStructure = true,
            HasChildren = true,
            NativeTypeName = "Struct",
        };

    private static S7CommPlusBrowseNode Structure(string name, string symbolPath, bool isArray = false) =>
        new()
        {
            Name = name,
            SymbolPath = symbolPath,
            IsStructure = true,
            HasChildren = true,
            IsArray = isArray,
        };

    private static S7CommPlusBrowseNode Leaf(string name, string symbolPath, string type = "Real") =>
        new()
        {
            Name = name,
            SymbolPath = symbolPath,
            NativeTypeName = type,
        };

    /// <summary>A fake symbol browser: children by symbol path, "" for the data blocks; records what was asked.</summary>
    private sealed class FakeBrowser(Dictionary<string, S7CommPlusBrowseNode[]> children)
    {
        public List<string> Asked { get; } = [];

        public Task<IReadOnlyList<S7CommPlusBrowseNode>> ChildrenOf(S7CommPlusBrowseNode? node, CancellationToken _)
        {
            string key = node?.SymbolPath ?? string.Empty;
            Asked.Add(key);

            return Task.FromResult<IReadOnlyList<S7CommPlusBrowseNode>>(children[key]);
        }
    }

    [Fact]
    public async Task BuildAsync_DataBlockWithStructure_ObjectsAndVariables()
    {
        FakeBrowser browser = new(
            new()
            {
                [""] = [Block("DB1", "DB1")],
                ["DB1"] = [Structure("Motor", "DB1.Motor"), Leaf("Count", "DB1.Count", "Int")],
                ["DB1.Motor"] = [Leaf("Speed", "DB1.Motor.Speed"), Leaf("On", "DB1.Motor.On", "Bool")],
            }
        );

        DataSourceBrowseResult result = await S7PlusSymbolTree.BuildAsync(browser.ChildrenOf, maxNodes: 100, Ct);

        Assert.False(result.IsTruncated);
        DataSourceNode db = Assert.Single(result.Nodes);
        Assert.Equal(
            ("DB1", "DB1", DataSourceNodeKind.Object, (string?)null, true),
            (db.Path, db.Name, db.Kind, db.DataType, db.IsSelectable)
        );
        Assert.Equal(["Motor", "Count"], db.Children.Select(child => child.Name));
        Assert.Equal((DataSourceNodeKind.Variable, "Int"), (db.Children[1].Kind, db.Children[1].DataType));

        DataSourceNode motor = db.Children[0];
        Assert.Equal((DataSourceNodeKind.Object, "DB1.Motor"), (motor.Kind, motor.Path));
        Assert.Equal(
            [("DB1.Motor.Speed", "Speed", "Real"), ("DB1.Motor.On", "On", "Bool")],
            motor.Children.Select(leaf => (leaf.Path, leaf.Name, leaf.DataType!))
        );
        Assert.All(motor.Children, leaf => Assert.Equal(DataSourceNodeKind.Variable, leaf.Kind));
        Assert.All(motor.Children, leaf => Assert.True(leaf.IsSelectable));
    }

    [Fact]
    public async Task BuildAsync_ArrayOfStructures_ElementsBelowArray()
    {
        FakeBrowser browser = new(
            new()
            {
                [""] = [Block("DB1", "DB1")],
                ["DB1"] = [Structure("Steps", "DB1.Steps", isArray: true)],
                ["DB1.Steps"] = [Structure("Steps[0]", "DB1.Steps[0]"), Structure("Steps[1]", "DB1.Steps[1]")],
                ["DB1.Steps[0]"] = [Leaf("Name", "DB1.Steps[0].Name", "String")],
                ["DB1.Steps[1]"] = [Leaf("Name", "DB1.Steps[1].Name", "String")],
            }
        );

        DataSourceBrowseResult result = await S7PlusSymbolTree.BuildAsync(browser.ChildrenOf, maxNodes: 100, Ct);

        DataSourceNode steps = Assert.Single(Assert.Single(result.Nodes).Children);
        Assert.Equal(DataSourceNodeKind.Object, steps.Kind);
        Assert.Equal(["DB1.Steps[0]", "DB1.Steps[1]"], steps.Children.Select(element => element.Path));
        Assert.Equal("DB1.Steps[1].Name", Assert.Single(steps.Children[1].Children).Path);
    }

    [Fact]
    public async Task BuildAsync_PrimitiveArray_OneVariableNotExpanded()
    {
        S7CommPlusBrowseNode values = new()
        {
            Name = "Values",
            SymbolPath = "DB1.Values",
            NativeTypeName = "Array[0..9] of Real",
            IsArray = true,
            HasChildren = true,
        };
        FakeBrowser browser = new(new() { [""] = [Block("DB1", "DB1")], ["DB1"] = [values] });

        DataSourceBrowseResult result = await S7PlusSymbolTree.BuildAsync(browser.ChildrenOf, maxNodes: 100, Ct);

        DataSourceNode node = Assert.Single(Assert.Single(result.Nodes).Children);
        Assert.Equal((DataSourceNodeKind.Variable, "Array[0..9] of Real"), (node.Kind, node.DataType));
        Assert.Empty(node.Children);
        Assert.DoesNotContain("DB1.Values", browser.Asked);
    }

    [Fact]
    public async Task BuildAsync_DottedDataBlockName_KeepsBrowserPathAndAsksByIt()
    {
        // The driver's flat list has this DB as SC.EX.db_AlarmList.Value, unquoted; the symbol browser quotes it.
        FakeBrowser browser = new(
            new()
            {
                [""] = [Block("SC.EX.db_AlarmList", "\"SC.EX.db_AlarmList\"")],
                ["\"SC.EX.db_AlarmList\""] = [Leaf("Value", "\"SC.EX.db_AlarmList\".Value")],
            }
        );

        DataSourceBrowseResult result = await S7PlusSymbolTree.BuildAsync(browser.ChildrenOf, maxNodes: 100, Ct);

        DataSourceNode db = Assert.Single(result.Nodes);
        Assert.Equal(("\"SC.EX.db_AlarmList\"", "SC.EX.db_AlarmList"), (db.Path, db.Name));
        Assert.Equal("\"SC.EX.db_AlarmList\".Value", Assert.Single(db.Children).Path);
    }

    [Fact]
    public async Task BuildAsync_MoreNodesThanMax_TruncatedAtMax()
    {
        // DB1, DB1.A, DB1.B, DB2, DB2.C = 5 nodes.
        FakeBrowser browser = new(
            new()
            {
                [""] = [Block("DB1", "DB1"), Block("DB2", "DB2")],
                ["DB1"] = [Leaf("A", "DB1.A"), Leaf("B", "DB1.B")],
                ["DB2"] = [Leaf("C", "DB2.C")],
            }
        );

        DataSourceBrowseResult result = await S7PlusSymbolTree.BuildAsync(browser.ChildrenOf, maxNodes: 3, Ct);

        Assert.True(result.IsTruncated);
        DataSourceNode db = Assert.Single(result.Nodes);
        Assert.Equal(["A", "B"], db.Children.Select(child => child.Name));
        Assert.DoesNotContain("DB2", browser.Asked);
    }

    [Fact]
    public async Task BuildAsync_ExactlyMaxNodes_NotTruncated()
    {
        FakeBrowser browser = new(
            new() { [""] = [Block("DB1", "DB1")], ["DB1"] = [Leaf("A", "DB1.A"), Leaf("B", "DB1.B")] }
        );

        DataSourceBrowseResult result = await S7PlusSymbolTree.BuildAsync(browser.ChildrenOf, maxNodes: 3, Ct);

        Assert.False(result.IsTruncated);
    }
}

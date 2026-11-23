using AndRod.Solutions.Domain.DataPoints;
using AndRod.Solutions.Infrastructure.S7Plus.Values;

namespace AndRod.Solutions.Infrastructure.S7Plus.Tests.Values;

public class S7PlusStructureValueTests
{
    private static S7PlusNode Leaf(string name, string path) => new(name, path, S7PlusNodeKind.Leaf, []);

    private static S7PlusNode Step(string name, string path) =>
        new(name, path, S7PlusNodeKind.Structure, [Leaf("Temp", path + ".Temp"), Leaf("On", path + ".On")]);

    private static S7PlusNode Steps() =>
        new(
            "Steps",
            "DB.Steps",
            S7PlusNodeKind.ArrayOfStructures,
            [Step("Steps[0]", "DB.Steps[0]"), Step("Steps[1]", "DB.Steps[1]")]
        );

    [Fact]
    public void Build_Leaf_ReturnsValue()
    {
        var (value, quality) = S7PlusStructureValue.Build(
            Leaf("A", "DB.A"),
            new Dictionary<string, LeafValue> { ["DB.A"] = LeafValue.Ok(5) }
        );

        Assert.Equal(5, value);
        Assert.Equal(DataQuality.Good, quality);
    }

    [Fact]
    public void Build_Structure_IsNestedDictionary()
    {
        S7PlusNode node = new(
            "Motor",
            "DB.Motor",
            S7PlusNodeKind.Structure,
            [Leaf("Speed", "DB.Motor.Speed"), Step("Step", "DB.Motor.Step")]
        );
        Dictionary<string, LeafValue> values = new()
        {
            ["DB.Motor.Speed"] = LeafValue.Ok(1.5),
            ["DB.Motor.Step.Temp"] = LeafValue.Ok(20.0),
            ["DB.Motor.Step.On"] = LeafValue.Ok(true),
        };

        var (value, quality) = S7PlusStructureValue.Build(node, values);

        var dict = Assert.IsType<Dictionary<string, object?>>(value);
        Assert.Equal(1.5, dict["Speed"]);
        var step = Assert.IsType<Dictionary<string, object?>>(dict["Step"]);
        Assert.Equal(20.0, step["Temp"]);
        Assert.Equal(true, step["On"]);
        Assert.Equal(DataQuality.Good, quality);
    }

    [Fact]
    public void Build_ArrayOfStructures_IsListOfDictionaries()
    {
        Dictionary<string, LeafValue> values = new()
        {
            ["DB.Steps[0].Temp"] = LeafValue.Ok(1.0),
            ["DB.Steps[0].On"] = LeafValue.Ok(true),
            ["DB.Steps[1].Temp"] = LeafValue.Ok(2.0),
            ["DB.Steps[1].On"] = LeafValue.Ok(false),
        };

        var (value, quality) = S7PlusStructureValue.Build(Steps(), values);

        var list = Assert.IsType<List<object?>>(value);
        Assert.Equal(2, list.Count);
        var second = Assert.IsType<Dictionary<string, object?>>(list[1]);
        Assert.Equal(2.0, second["Temp"]);
        Assert.Equal(false, second["On"]);
        Assert.Equal(DataQuality.Good, quality);
    }

    [Fact]
    public void Build_OneLeafBad_QualityBadAndValueNull()
    {
        Dictionary<string, LeafValue> values = new()
        {
            ["DB.Steps[0].Temp"] = LeafValue.Ok(1.0),
            ["DB.Steps[0].On"] = LeafValue.Bad("no access"),
            ["DB.Steps[1].Temp"] = LeafValue.Ok(2.0),
            ["DB.Steps[1].On"] = LeafValue.Ok(false),
        };

        var (value, quality) = S7PlusStructureValue.Build(Steps(), values);

        var list = Assert.IsType<List<object?>>(value);
        var first = Assert.IsType<Dictionary<string, object?>>(list[0]);
        Assert.Equal(1.0, first["Temp"]);
        Assert.Null(first["On"]);
        var second = Assert.IsType<Dictionary<string, object?>>(list[1]);
        Assert.Equal(2.0, second["Temp"]);
        Assert.Equal(false, second["On"]);
        Assert.Equal(DataQuality.Bad, quality);
    }

    [Fact]
    public void Build_BadLeaf_ValueNullQualityBad()
    {
        var (value, quality) = S7PlusStructureValue.Build(
            Leaf("A", "DB.A"),
            new Dictionary<string, LeafValue> { ["DB.A"] = LeafValue.Bad("no access") }
        );

        Assert.Null(value);
        Assert.Equal(DataQuality.Bad, quality);
    }

    [Fact]
    public void Build_StructureLeafMissing_NullAtLeafRestIntactQualityBad()
    {
        var (value, quality) = S7PlusStructureValue.Build(
            Step("Step", "DB.Step"),
            new Dictionary<string, LeafValue> { ["DB.Step.Temp"] = LeafValue.Ok(3.0) }
        );

        var dict = Assert.IsType<Dictionary<string, object?>>(value);
        Assert.Equal(3.0, dict["Temp"]);
        Assert.Null(dict["On"]);
        Assert.Equal(DataQuality.Bad, quality);
    }

    [Fact]
    public void Build_LeafMissingFromValues_IsBadNotException()
    {
        var (value, quality) = S7PlusStructureValue.Build(Leaf("A", "DB.A"), new Dictionary<string, LeafValue>());

        Assert.Null(value);
        Assert.Equal(DataQuality.Bad, quality);
    }

    [Fact]
    public void LeafPaths_DepthFirst()
    {
        Assert.Equal(
            ["DB.Steps[0].Temp", "DB.Steps[0].On", "DB.Steps[1].Temp", "DB.Steps[1].On"],
            Steps().LeafPaths()
        );
    }
}

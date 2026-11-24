using AndRod.Solutions.Domain.DataSources.S7Plus;

namespace AndRod.Solutions.Domain.Tests.VariableEndpoints.S7Plus;

public class S7PlusDataSourceVariableTests
{
    [Theory]
    [InlineData("dbD_Recipe.Recipe.Steps[0]", "Steps[0]")]
    [InlineData("dbA.B", "B")]
    [InlineData("dbA", "dbA")]
    [InlineData("dbA.Arr[a.b].C", "C")]
    [InlineData("dbA.Arr[a.b]", "Arr[a.b]")]
    public void Create_WithoutName_UsesLastSegment(string path, string expected)
    {
        Assert.Equal(expected, S7PlusDataSourceVariable.Create(path).Name);
    }

    [Fact]
    public void Create_WithName_UsesTrimmedName()
    {
        var v = S7PlusDataSourceVariable.Create("dbA.B", "  Temp ");

        Assert.Equal("dbA.B", v.Path);
        Assert.Equal("Temp", v.Name);
        Assert.True(v.Id.IsInitialized());
    }

    [Fact]
    public void Create_NullPath_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => S7PlusDataSourceVariable.Create(null!));
    }
}

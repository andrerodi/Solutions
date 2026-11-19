using AndRod.Solutions.Domain.DataTargets;

namespace AndRod.Solutions.Domain.Tests.DataTargets;

public class TopicTemplateTests
{
    [Fact]
    public void Render_WithoutPlaceholders_ReturnsTemplateUnchanged()
    {
        TopicTemplate template = TopicTemplate.Parse("plant/line1");

        Assert.Same(template.Template, template.Render(_ => "x"));
        Assert.Empty(template.Placeholders);
    }

    [Fact]
    public void Render_ReplacesEveryPlaceholder()
    {
        TopicTemplate template = TopicTemplate.Parse("plant/{sourceId}/{path}/{sourceId}");

        string rendered = template.Render(name => name.ToUpperInvariant());

        Assert.Equal("plant/SOURCEID/PATH/SOURCEID", rendered);
        Assert.Equal(["sourceId", "path"], template.Placeholders);
    }

    [Fact]
    public void Render_UnresolvedPlaceholder_IsKeptAsWritten()
    {
        TopicTemplate template = TopicTemplate.Parse("plant/{unknown}/{path}");

        Assert.Equal("plant/{unknown}/p", template.Render(name => name == "path" ? "p" : null));
    }

    [Theory]
    [InlineData("a/{}/b")]
    [InlineData("a/{1abc}/b")]
    [InlineData("a/{not closed")]
    [InlineData("a/{with space}")]
    public void Parse_TextThatIsNoPlaceholder_IsLiteral(string text)
    {
        TopicTemplate template = TopicTemplate.Parse(text);

        Assert.Empty(template.Placeholders);
        Assert.Equal(text, template.Render(_ => "x"));
        Assert.True(template.HasMalformedPlaceholders);
    }

    [Fact]
    public void HasMalformedPlaceholders_IsFalseForWellFormedTemplates()
    {
        Assert.False(TopicTemplate.Parse("plant/{sourceId}/{machine}").HasMalformedPlaceholders);
    }

    [Fact]
    public void UnknownPlaceholders_ListsOnlyUnknownNames()
    {
        TopicTemplate template = TopicTemplate.Parse("{sourceId}/{line}/{variableId}/{Path}");

        // Names are case-sensitive.
        Assert.Equal(["line", "Path"], template.UnknownPlaceholders);
    }
}

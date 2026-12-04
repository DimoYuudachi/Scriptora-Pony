using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Templates;
using Xunit;

namespace OjtAssistant.Tests.Templates;

public sealed class TemplateDefinitionTests
{
    [Fact]
    public void GetAllFields_ReturnsFieldsFromAllSections()
    {
        var definition = new TemplateDefinition
        {
            Name = "Test Template",
            TargetSheetName = "Sheet1",

            Sections = new[]
            {
                new TemplateSection
                {
                    Id = "section1",
                    Name = "Section 1",
                    Fields = new[]
                    {
                        CreateField("field1", 1, 1),
                        CreateField("field2", 1, 2)
                    }
                },

                new TemplateSection
                {
                    Id = "section2",
                    Name = "Section 2",
                    Fields = new[]
                    {
                        CreateField("field3", 2, 1)
                    }
                }
            }
        };

        var fields = definition.GetAllFields().ToArray();

        Assert.Equal(3, fields.Length);

        Assert.Equal(
            new[] { "field1", "field2", "field3" },
            fields.Select(field => field.Id).ToArray());
    }

    [Fact]
    public void GetAllFields_ReturnsEmptyWhenNoSections()
    {
        var definition = new TemplateDefinition
        {
            Name = "Empty Template",
            TargetSheetName = "Sheet1"
        };

        Assert.Empty(definition.GetAllFields());
    }

    private static TemplateField CreateField(
        string id,
        int row,
        int column)
    {
        var position = new CellPosition(row, column);

        return new TemplateField
        {
            Id = id,
            Name = id,
            Range = new CellRange(position, position),
            DataType = FieldDataType.Text
        };
    }
}

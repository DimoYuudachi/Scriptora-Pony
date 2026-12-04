namespace OjtAssistant.Core.Models.Templates;

/// <summary>
/// AIによるテンプレート分析結果
/// </summary>
public sealed class TemplateDefinition
{
    public required string Name { get; init; }

    public string DocumentType { get; init; } = "";

    public string Description { get; init; } = "";

    public required string TargetSheetName { get; init; }

    public IReadOnlyList<string> ReferenceSheetNames
    {
        get;
        init;
    } = Array.Empty<string>();

    public IReadOnlyList<TemplateSection> Sections
    {
        get;
        init;
    } = Array.Empty<TemplateSection>();

    public string GeneralInstructions { get; init; } = "";

    public IEnumerable<TemplateField> GetAllFields()
    {
        return Sections.SelectMany(
            section => section.Fields);
    }
}

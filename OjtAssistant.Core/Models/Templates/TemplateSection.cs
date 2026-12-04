namespace OjtAssistant.Core.Models.Templates;

/// <summary>
/// テンプレートの入力セクション
/// </summary>
public sealed class TemplateSection
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    public string Description { get; init; } = "";

    public IReadOnlyList<TemplateField> Fields { get; init; }
        = Array.Empty<TemplateField>();
}
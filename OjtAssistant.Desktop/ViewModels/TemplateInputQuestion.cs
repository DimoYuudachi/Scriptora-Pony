using CommunityToolkit.Mvvm.ComponentModel;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Desktop.Resources;

namespace OjtAssistant.Desktop.ViewModels;

public sealed record TemplateInputAnswer(string Label, string? Value);

public sealed partial class TemplateInputQuestion(string id, string label, IReadOnlyList<TemplateInputAnswer> answers)
    : ObservableObject
{
    public string Id { get; } = id;
    public string Label { get; } = label;
    public IReadOnlyList<TemplateInputAnswer> Answers { get; } = answers;
    [ObservableProperty] private TemplateInputAnswer? answer;

    public static IReadOnlyList<TemplateInputQuestion> From(TemplateVersion version)
    {
        var fields = version.Definition.GetAllFields().ToDictionary(field => field.Id);
        return version.Conditions.Where(pair => !pair.Value.FromField).GroupBy(pair => pair.Value.InputId)
            .Select(group =>
            {
                var values = group.Select(pair => pair.Value.ExpectedValue).Distinct().ToArray();
                var answers = values.Where(value => value is not null).Select(value => new TemplateInputAnswer(value!, value)).ToList();
                if (values.Contains(null))
                {
                    var present = "1";
                    while (values.Contains(present)) present += "1";
                    answers.Add(new(UiText.Get("Template.HasValue"), present));
                }
                answers.Add(new(UiText.Get("Template.NoValue"), null));
                var names = string.Join("、", group.Select(pair => fields[pair.Key].Name));
                return new TemplateInputQuestion(group.Key, UiText.Format("Template.Condition", names, group.Key), answers);
            }).ToArray();
    }
}

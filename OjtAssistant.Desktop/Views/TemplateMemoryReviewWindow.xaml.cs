using System.Windows;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Desktop.Resources;

namespace OjtAssistant.Desktop.Views;

public partial class TemplateMemoryReviewWindow : Window
{
    private readonly CandidateRow[] _rows;
    public IReadOnlyList<TemplateMemoryReviewChoice> Choices { get; private set; } = [];

    public TemplateMemoryReviewWindow(IReadOnlyList<TemplatePendingReview> pending)
    {
        InitializeComponent();
        _rows = pending.Select(item => new CandidateRow(item)).ToArray();
        Candidates.ItemsSource = _rows;
    }

    private void Apply(object sender, RoutedEventArgs args)
    {
        if (_rows.Any(row => row.AllowsFieldChoice && row.FieldId is null &&
            row.Decision is ReviewDecision.Confirm or ReviewDecision.Reuse))
        {
            ReviewError.Text = UiText.Get("Template.MemorySelectField");
            return;
        }
        Choices = _rows.Where(row => row.Decision != ReviewDecision.Later).Select(row =>
            new TemplateMemoryReviewChoice(row.Item.Id, row.Item.Revision, row.Decision != ReviewDecision.Reject,
                row.Decision == ReviewDecision.Reuse ? row.Use : null, FieldId: row.FieldId)).ToArray();
        DialogResult = true;
    }

    private void ConfirmAll(object sender, RoutedEventArgs args)
    {
        foreach (var row in _rows.Where(row => row.Decision == ReviewDecision.Later &&
            !row.Item.NeedsComparison && (!row.AllowsFieldChoice || row.FieldId is not null)))
            row.Decision = ReviewDecision.Confirm;
        Candidates.Items.Refresh();
    }

    private enum ReviewDecision { Later, Confirm, Reuse, Reject }
    private sealed record ReviewOption(ReviewDecision Value, string Label);

    private sealed class CandidateRow(TemplatePendingReview item)
    {
        public TemplatePendingReview Item { get; } = item;
        public string Source => string.Join("、", Item.SheetNames);
        public string Field => Item.FieldName;
        public bool AllowsFieldChoice => Item.FieldChoices is not null;
        public IReadOnlyDictionary<string, string>? Fields => Item.FieldChoices;
        public string? FieldId { get; set; } = item.SuggestedFieldId;
        public string Content => Item.Content;
        public string? Evidence => Item.Evidence;
        public TemplateMemoryUse? Use => Item.Kind switch
        {
            TemplateMemoryKind.StableFact => TemplateMemoryUse.StableFact,
            TemplateMemoryKind.WritingStyle => TemplateMemoryUse.WritingStyle,
            TemplateMemoryKind.FieldRule => TemplateMemoryUse.FieldRule,
            _ => null
        };
        public string Purpose => UiText.Get(Use switch
        {
            TemplateMemoryUse.StableFact => "Template.MemoryStableFact",
            TemplateMemoryUse.WritingStyle => "Template.MemoryStyle",
            TemplateMemoryUse.FieldRule => "Template.MemoryRule",
            _ => "Template.MemoryEvent"
        }) + (Item.NeedsComparison ? Environment.NewLine + UiText.Get("Template.MemoryCompare") : "");
        public ReviewDecision Decision { get; set; }
        public IReadOnlyList<ReviewOption> Options { get; } = Enum.GetValues<ReviewDecision>()
            .Where(decision => decision != ReviewDecision.Reuse || item.Kind != TemplateMemoryKind.HistoricalEvent)
            .Select(decision => new ReviewOption(decision, UiText.Get($"Template.Memory{decision}"))).ToArray();
    }
}

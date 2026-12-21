using OjtAssistant.Desktop.Resources;
using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Desktop.Configuration;

namespace OjtAssistant.Desktop.ViewModels;

/// <summary>
/// 文書作成画面のViewModel
/// </summary>
public sealed partial class DocumentCreationViewModel
    : ObservableObject
{
    private readonly IDocumentCreationWorkflow _workflow;
    private readonly IMemoryStore _memoryStore;
    private readonly AiSettings _settings;
    private readonly string _sourceFilePath;
    private readonly MemoryScope _scope;
    private CancellationTokenSource? generationCancellation;
    public GenerationActivity Activity { get; }
    private WorkflowDraft? _draft;
    private WorkflowCheckpoint? _completedCheckpoint;

    [ObservableProperty] private string lastMemorySave = string.Empty;
    [ObservableProperty] private string usedMemoryDates = string.Empty;
    private int memoryReadRevision;

    internal async Task RefreshMemorySaveAsync()
    {
        var revision = ++memoryReadRevision;
        string message;
        try
        {
            var snapshot = await _memoryStore.LoadAsync(_scope);
            var latest = snapshot?.Entries.Where(entry => _workflow is TemplateCreationWorkflow template
                    ? entry.TemplateRegistrationId == template.Selection.TemplateId && entry.DocumentId == template.Selection.DocumentId
                    : entry.TemplateRegistrationId is null)
                .Max(entry => (DateTimeOffset?)entry.UpdatedAt);
            message = latest.HasValue ? UiText.Format("Memory.LastSave", latest.Value.ToLocalTime())
                : UiText.Get("Memory.NoSave");
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError("Memory status unavailable ({0}).", exception.GetType().Name);
            message = UiText.Get("Memory.UnknownSave");
        }
        if (revision == memoryReadRevision) LastMemorySave = message;
    }

    public bool IsTemplate => _workflow is TemplateCreationWorkflow;
    internal void SetHistoryReview(
        Func<IReadOnlyList<TemplatePendingReview>, CancellationToken, Task<IReadOnlyList<TemplateMemoryReviewChoice>>> review)
    {
        if (_workflow is TemplateCreationWorkflow template) template.ReviewHistoryAsync = review;
    }

    public bool IsWeekly => !IsTemplate;
    public IReadOnlyList<TemplateInputQuestion> Questions { get; } = [];
    public string InputLabel => UiText.Get(IsTemplate ? "Template.Input" : "Work.Label");
    public string WeekLabel => IsTemplate ? TargetSheetName : UiText.Format("Week.Formatted", TargetDate);

    public string TargetSheetName { get; }

    public ObservableCollection<EditableFieldViewModel>
        GeneratedFields
    { get; } = new();

    [ObservableProperty]
    private string workContent = string.Empty;

    [ObservableProperty]
    private string additionalInstructions = string.Empty;

    [ObservableProperty]
    private DateTime targetDate = DateTime.Today;

    [ObservableProperty]
    private string statusMessage = string.Empty;

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private string templateName = string.Empty;

    [ObservableProperty]
    private string outputFilePath = string.Empty;

    public DocumentCreationViewModel(
        IDocumentCreationWorkflow workflow,
        IMemoryStore memoryStore,
        UiPreferences preferences,
        AiSettings settings,
        string sourceFilePath,
        string targetSheetName)
    {
        _workflow = workflow;
        if (workflow is TemplateCreationWorkflow template)
        {
            Questions = TemplateInputQuestion.From(template.Version);
            foreach (var question in Questions)
                question.PropertyChanged += (_, _) =>
                {
                    OnPropertyChanged(nameof(CanStartGeneration));
                    GenerateCommand.NotifyCanExecuteChanged();
                    if (_completedCheckpoint is null) _draft = null;
                    ExportCommand.NotifyCanExecuteChanged();
                };
        }
        _memoryStore = memoryStore;
        Activity = new GenerationActivity(preferences);
        _settings = settings;
        _sourceFilePath = sourceFilePath;
        TargetSheetName = targetSheetName;
        if (DateTime.TryParseExact(targetSheetName, "'OJT_'yyMMdd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var week))
            TargetDate = week;

        _scope = new MemoryScope(
            settings.MemoryUserId,
            "default");
    }

    /// <summary>
    /// 入力された作業内容から文書を生成する
    /// </summary>
    private static readonly HashSet<string> PromptHeadings = [UiText.Get("Message.038"), UiText.Get("Message.039"), UiText.Get("Message.040")];
    private string[] WorkLines() => IsTemplate ? (string.IsNullOrWhiteSpace(WorkContent) ? [] : [WorkContent]) : WorkContent.Split(["\r\n", "\n"],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(line => !PromptHeadings.Contains(line)).ToArray();
    public bool IsWorkContentEmpty => string.IsNullOrWhiteSpace(WorkContent);
    public string InputHint => !IsTemplate && WorkLines().Length == 0 ? UiText.Get("Message.041") : "";
    public bool CanStartGeneration => !IsBusy && WorkLines().Length > 0 && Questions.All(item => item.Answer is not null);
    private bool CanGenerate() => CanStartGeneration;

    [RelayCommand]
    private void AddPrompt(string heading)
    {
        if (IsBusy) return;
        WorkContent += (WorkContent.Length > 0 && !WorkContent.EndsWith('\n') ? Environment.NewLine : "") + heading + "：";
    }

    partial void OnWorkContentChanged(string value)
    {
        GenerateCommand.NotifyCanExecuteChanged();
        InvalidateSheetDraft();
        OnPropertyChanged(nameof(IsWorkContentEmpty));
        OnPropertyChanged(nameof(InputHint));
        OnPropertyChanged(nameof(CanStartGeneration));
    }
    partial void OnIsBusyChanged(bool value)
    {
        GenerateCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(InputHint));
        OnPropertyChanged(nameof(CanStartGeneration));
        ExportCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void CancelGeneration()
    {
        if (generationCancellation is null) return;
        Activity.Cancelling();
        generationCancellation.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanGenerate))]
    private async Task GenerateAsync()
    {
        if (!CanGenerate()) return;
        using var cancellation = new CancellationTokenSource();
        generationCancellation = cancellation;
        var token = cancellation.Token;
        IsBusy = true;
        StatusMessage = string.Empty;
        UsedMemoryDates = string.Empty;
        _draft = null;
        _completedCheckpoint = null;
        CanRetryLearning = false;
        GeneratedFields.Clear();
        OutputFilePath = string.Empty;
        Activity.Start();

        try
        {
            if (_workflow is TemplateCreationWorkflow template)
                template.ConfirmedInputs = Questions.ToDictionary(item => item.Id, item => item.Answer!.Value);
            var draft = await _workflow.GenerateAsync(_scope, _sourceFilePath, TargetSheetName,
                DateOnly.FromDateTime(TargetDate), WorkLines(), AdditionalInstructions, _settings.GetProcessingMode(),
                Activity.Synchronizing, Activity.Generating, token);
            token.ThrowIfCancellationRequested();
            if (draft is null)
            {
                Activity.Finish(GenerationState.PartiallySucceeded, UiText.Get("Message.042"));
                return;
            }

            var definitions = draft.Template.GetAllFields().ToDictionary(field => field.Id);
            foreach (var generated in draft.Generation.Fields)
            {
                var definition = definitions[generated.FieldId];
                GeneratedFields.Add(new EditableFieldViewModel
                {
                    FieldId = generated.FieldId,
                    Name = definition.Name,
                    Position = definition.Range.Start,
                    IsHistoricalDraft = !generated.HasEvidence,
                    Reason = IsTemplate ? string.Join(Environment.NewLine, draft.TemplateContext!.Facts
                        .Where(item => generated.EvidenceIds.Contains(item.Fact.Id)).Select(item => item.Fact.Content)
                        .Append(generated.Reason).Where(text => !string.IsNullOrWhiteSpace(text))) : generated.Reason ?? "",
                    Value = generated.Value
                });
            }
            if (IsTemplate)
            {
                var generatedIdsForTemplate = GeneratedFields.Select(field => field.FieldId).ToHashSet();
                foreach (var field in definitions.Values.Where(field => !generatedIdsForTemplate.Contains(field.Id)))
                    GeneratedFields.Add(new EditableFieldViewModel { FieldId = field.Id, Name = field.Name, Position = field.Range.Start });
            }
            _draft = draft;
            UsedMemoryDates = IsTemplate ? "" : draft.UsedMemoryDates.Count == 0 ? UiText.Get("Memory.Unused")
                : UiText.Format("Memory.UsedDates", string.Join("、", draft.UsedMemoryDates.Select(date => date.ToString("yyyy/MM/dd"))));
            var generatedIds = draft.Generation.Fields.Select(field => field.FieldId).ToHashSet();
            var omitted = IsTemplate ? definitions.Count - draft.Generation.Fields.Count :
                definitions.Values.Count(field => field.AllowHistoricalDraft && !generatedIds.Contains(field.Id));
            var summary = omitted > 0
                ? UiText.Format("Result.Partial", IsTemplate ? definitions.Count : GeneratedFields.Count + omitted, omitted)
                : UiText.Format("Result.Succeeded", GeneratedFields.Count);
            Activity.Finish(omitted > 0 || GeneratedFields.Count == 0
                    ? GenerationState.PartiallySucceeded : GenerationState.Succeeded,
                summary);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Activity.Finish(GenerationState.Cancelled, UiText.Get("Message.044"));
        }
        catch (Exception exception)
        {
            Activity.Finish(GenerationState.Failed, UiText.Get("Message.045"),
                UiError.Message(exception, "Error.Generate", chatGpt: _settings.UseChatGpt));
        }
        finally
        {
            await RefreshMemorySaveAsync();
            generationCancellation = null;
            IsBusy = false;

        }
    }

    /// <summary>
    /// 確認済みの内容をExcelに出力する
    /// </summary>
    private bool CanExport() => !IsBusy && _draft is not null && _completedCheckpoint is null &&
        string.IsNullOrEmpty(OutputFilePath) && GeneratedFields.Count > 0;

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (_draft is null ||
            _completedCheckpoint is not null)
        {
            StatusMessage =
                UiText.Get("Message.046");

            return;
        }

        var approvedFields = GeneratedFields
            .Where(field => field.IsApproved)
            .Select(field => field.ToApprovedField())
            .ToArray();

        if (!IsTemplate && approvedFields.Length == 0)
        {
            StatusMessage =
                UiText.Get("Message.047");

            return;
        }

        if (pages is not null)
        {
            foreach (var page in pages)
            {
                if (!page.CanExport() || !page.IsTemplate && !page.GeneratedFields.Any(field => field.IsApproved))
                {
                    StatusMessage = UiText.Format("Sheets.Check", page.TargetSheetName);
                    return;
                }
            }
        }

        var dialog = new SaveFileDialog
        {
            Title = UiText.Get("Message.048"),
            Filter = UiText.Get("Message.016"),
            DefaultExt = ".xlsx",
            AddExtension = true,

            FileName =
                Path.GetFileNameWithoutExtension(
                    _sourceFilePath) + UiText.Get("Message.049")
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        Activity.Dismiss();
        IsBusy = true;
        StatusMessage = UiText.Get("Message.050");

        try
        {
            if (pages is not null)
            {
                await ExportWorkbookAsync(dialog.FileName, pages);
                return;
            }
            _completedCheckpoint = await _workflow.ExportAsync(_draft, approvedFields, dialog.FileName,
                destination => OutputFilePath = destination);
            StatusMessage = UiText.Get("Message.051");

            if (!_completedCheckpoint.EmptyReviewConfirmed) await LearnMemoryAsync(_completedCheckpoint);
        }
        catch (Exception exception)
        {
            StatusMessage =
                string.IsNullOrEmpty(OutputFilePath)
                    ? UiError.Message(exception, "Error.FileExport")
                    : UiText.Get("Error.ExportCompletion");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>
    /// 完了した文書から長期記憶を抽出する
    /// </summary>
    private async Task<bool> LearnMemoryAsync(WorkflowCheckpoint checkpoint, CancellationToken token = default)
    {
        var succeeded = false;
        try
        {
            StatusMessage =
                UiText.Get("Message.052");

            var instructions = AdditionalInstructions
                .Split(
                    new[] { "\r\n", "\n" },
                    StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries);

            if (checkpoint.Publication is null)
                await _workflow.LearnExportAsync(checkpoint, instructions);
            else if (_settings.MemoryUserId != _scope.UserId || !MatchesWorkflow(checkpoint) ||
                checkpoint.Publication.ConnectionHash != ConnectionHash() ||
                await workbookPublisher!.LearnAsync(checkpoint, _settings.GetProcessingMode(), saved => LearnSavedAsync(saved, token), token: token)
                    == WorkbookLearningState.Pending)
                throw new UnauthorizedAccessException();
            succeeded = true;
            CanRetryLearning = false;
            StatusMessage =
                UiText.Get(IsTemplate ? "Template.Saved" : "Message.053");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception exception)
        {
            MemoryDiagnostics.RecordExportFailure(exception, _settings.UseChatGpt);
            CanRetryLearning = IsTemplate || checkpoint.Publication is not null;
            StatusMessage = UiText.Format("Memory.SaveFailed",
                UiError.Message(exception, "Memory.SaveFailedDetails", chatGpt: _settings.UseChatGpt));
        }
        await RefreshMemorySaveAsync();
        return succeeded;
    }

    [ObservableProperty] private bool canRetryLearning;

    [RelayCommand]
    private async Task RetryLearningAsync()
    {
        if (!CanRetryLearning || IsBusy || _completedCheckpoint is null) return;
        IsBusy = true;
        try { if (!_completedCheckpoint.EmptyReviewConfirmed) await LearnMemoryAsync(_completedCheckpoint); }
        finally { IsBusy = false; }
    }
}

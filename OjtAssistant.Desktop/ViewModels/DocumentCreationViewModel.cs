using OjtAssistant.Desktop.Resources;
using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Desktop.Configuration;
using System.Security.Cryptography;
using System.Text;

namespace OjtAssistant.Desktop.ViewModels;

/// <summary>
/// 文書作成画面のViewModel
/// </summary>
public sealed partial class DocumentCreationViewModel
    : ObservableObject
{
    private readonly IServiceProvider _services;
    private readonly AiSettings _settings;
    private readonly SpreadsheetDocument _document;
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
            var store = _services.GetRequiredService<IMemoryStore>();
            var snapshot = await store.LoadAsync(_scope);
            var latest = snapshot?.Entries.Max(entry => (DateTimeOffset?)entry.UpdatedAt);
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

    public string WeekLabel => UiText.Format("Week.Formatted", TargetDate);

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
        IServiceProvider services,
        AiSettings settings,
        SpreadsheetDocument document,
        string sourceFilePath,
        string targetSheetName)
    {


        _services = services;
        Activity = new GenerationActivity(services.GetRequiredService<UiPreferences>());
        _settings = settings;
        _document = document;
        _sourceFilePath = sourceFilePath;
        TargetSheetName = targetSheetName;
        if (DateTime.TryParseExact(targetSheetName, "'OJT_'yyMMdd",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var week))
            TargetDate = week;

        _scope = new MemoryScope(
            settings.MemoryUserId,
            "default");
    }

    private MemoryProcessingMode GetProcessingMode()
    {
        return _settings.UseChatGpt ||
               !_settings.GetOptions().Endpoint.IsLoopback
            ? MemoryProcessingMode.ExternalAi
            : MemoryProcessingMode.Local;
    }

    /// <summary>
    /// 入力された作業内容から文書を生成する
    /// </summary>
    private static readonly HashSet<string> PromptHeadings = [UiText.Get("Message.038"), UiText.Get("Message.039"), UiText.Get("Message.040")];
    private string[] WorkLines() => WorkContent.Split(["\r\n", "\n"],
        StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Where(line => !PromptHeadings.Contains(line)).ToArray();
    public bool IsWorkContentEmpty => string.IsNullOrWhiteSpace(WorkContent);
    public string InputHint => WorkLines().Length == 0 ? UiText.Get("Message.041") : "";
    public bool CanStartGeneration => !IsBusy && WorkLines().Length > 0;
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
        GeneratedFields.Clear();
        OutputFilePath = string.Empty;
        Activity.Start();

        try
        {
            var source = await Task.Run(async () => {
                var before = await ReadSourceHashAsync(token);
                var fresh = _services.GetService<ISpreadsheetReader>()?.Read(_sourceFilePath) ?? _document;
                if (before != await ReadSourceHashAsync(token)) throw new InvalidDataException("元のファイルが変更されています。ファイルを選び直してください。");
                return (Document: fresh, Hash: before);
            }, token);
            var history = _services.GetService<WeeklyHistoryMemoryService>();
            if (history is not null)
            {
                Activity.Synchronizing();
                var checkpoints = _services.GetService<IWorkflowCheckpointStore>();
                var reader = _services.GetService<ISpreadsheetReader>();
                if (checkpoints is not null && reader is not null)
                    await Task.Run(() => history.RecoverExportsAsync(_scope, _sourceFilePath, DateOnly.FromDateTime(TargetDate), checkpoints, reader, token), token);
                await Task.Run(() => history.SynchronizeAsync(source.Document, _sourceFilePath, DateOnly.FromDateTime(TargetDate), _scope, token), token);
            }
            var template = await Task.Run(() => WeeklyReportLearner.LearnCachedAsync(
                source.Document, TargetSheetName, _scope, _services.GetRequiredService<ITemplateAnalysisCache>(), token),
                token);
            token.ThrowIfCancellationRequested();
            if (!template.GetAllFields().Any())
            {
                Activity.Finish(GenerationState.PartiallySucceeded, UiText.Get("Message.042"));
                return;
            }
            Activity.Generating();
            var facts = WorkLines()
                .Select((content, index) => new GenerationFact { Id = $"fact-{index + 1}", Content = content })
                .ToArray();
            var request = new ContentGenerationRequest
            {
                Scope = _scope,
                ExpectedSourceHash = source.Hash,
                TemplateId = $"{template.DocumentType}:{TargetSheetName}",
                Template = template,
                TargetFieldIds = template.GetAllFields().Select(field => field.Id).ToArray(),
                TargetDate = DateOnly.FromDateTime(TargetDate),
                Facts = facts,
                AdditionalInstructions = AdditionalInstructions,
                ProcessingMode = GetProcessingMode(),
                MaximumSensitivity = MemorySensitivity.Internal,
                AllowExternalProcessing = GetProcessingMode() == MemoryProcessingMode.ExternalAi
            };
            var workflow = _services.GetRequiredService<IDocumentWorkflowService>();
            var draft = await Task.Run(() => workflow.GenerateDraftAsync(_sourceFilePath, request, token),
                token);
            token.ThrowIfCancellationRequested();
            var definitions = template.GetAllFields().ToDictionary(field => field.Id);
            foreach (var generated in draft.Generation.Fields)
            {
                var definition = definitions[generated.FieldId];
                GeneratedFields.Add(new EditableFieldViewModel
                {
                    FieldId = generated.FieldId,
                    Name = definition.Name,
                    Position = definition.Range.Start,
                    IsHistoricalDraft = !generated.HasEvidence,
                    Reason = generated.Reason ?? "",
                    Value = generated.Value
                });
            }
            _draft = draft;
            UsedMemoryDates = draft.UsedMemoryDates.Count == 0 ? UiText.Get("Memory.Unused")
                : UiText.Format("Memory.UsedDates", string.Join("、", draft.UsedMemoryDates.Select(date => date.ToString("yyyy/MM/dd"))));
            var generatedIds = draft.Generation.Fields.Select(field => field.FieldId).ToHashSet();
            var omitted = definitions.Values.Count(field => field.AllowHistoricalDraft && !generatedIds.Contains(field.Id));
            var summary = omitted > 0
                ? UiText.Format("Result.Partial", GeneratedFields.Count + omitted, omitted)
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
    private bool CanExport() => !IsBusy && _draft is not null && _completedCheckpoint is null && GeneratedFields.Count > 0;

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

        if (approvedFields.Length == 0)
        {
            StatusMessage =
                UiText.Get("Message.047");

            return;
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
            var recovery = _services
                .GetRequiredService<WorkflowRecoveryService>();

            var checkpoint = await recovery.ResumeAsync(
                _scope,
                _draft.Id);

            checkpoint = await recovery.SaveReviewAsync(
                _scope,
                _draft.Id,
                checkpoint.Revision,
                approvedFields);

            var workflow = _services
                .GetRequiredService<IDocumentWorkflowService>();

            var result = await workflow.ExportAsync(
                new WorkflowExportRequest
                {
                    Scope = _scope,
                    Draft = _draft,

                    ApprovedFields = approvedFields,

                    OutputFilePath = dialog.FileName
                });

            OutputFilePath = result.OutputFilePath;

            _completedCheckpoint =
                await recovery.CompleteAsync(
                    _scope,
                    _draft.Id,
                    checkpoint.Revision,
                    result);
            StatusMessage = UiText.Get("Message.051");

            await LearnMemoryAsync();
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
    private async Task LearnMemoryAsync()
    {
        try
        {
            StatusMessage =
                UiText.Get("Message.052");

            var instructions = AdditionalInstructions
                .Split(
                    new[] { "\r\n", "\n" },
                    StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries);

            var history = _services.GetRequiredService<WeeklyHistoryMemoryService>();
            await Task.Run(() => history.LearnExportAsync(_completedCheckpoint!, instructions, _services.GetRequiredService<ISpreadsheetReader>()));
            StatusMessage =
                UiText.Get("Message.053");
        }
        catch (Exception exception)
        {
            System.Diagnostics.Trace.TraceError("Memory persistence failed ({0}). {1}",
                exception.GetType().Name, exception.StackTrace);
            StatusMessage = UiText.Format("Memory.SaveFailed",
                UiError.Message(exception, "Memory.SaveFailedDetails", chatGpt: _settings.UseChatGpt));
        }
        await RefreshMemorySaveAsync();
    }

    private async Task<string> ReadSourceHashAsync(CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(_sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
    }
}


















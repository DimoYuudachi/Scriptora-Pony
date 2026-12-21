using OjtAssistant.Application.Services.Workflow;
using OjtAssistant.Desktop.Resources;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Desktop.ViewModels;

public sealed partial class DocumentCreationViewModel
{
    private IReadOnlyList<DocumentCreationViewModel>? pages;
    private WorkbookPublisher? workbookPublisher;
    private CancellationTokenSource? workbookLearning;
    internal bool CanClose => !IsBusy || workbookLearning is not null;
    internal void CancelWorkbookLearning() => workbookLearning?.Cancel();
    internal bool HasDraft => _draft is not null;

    internal void AttachWorkbook(IReadOnlyList<DocumentCreationViewModel> group, WorkbookPublisher publisher)
    {
        pages = group.Count > 1 ? group : null;
        workbookPublisher = publisher;
    }

    partial void OnAdditionalInstructionsChanged(string value) => InvalidateSheetDraft();

    private void InvalidateSheetDraft()
    {
        if (pages is null || _draft is null || _completedCheckpoint is not null) return;
        _draft = null;
        StatusMessage = UiText.Get("Sheets.Changed");
        ExportCommand.NotifyCanExecuteChanged();
    }

    internal async Task RecoverWorkbookAsync(CancellationToken token)
    {
        if (workbookPublisher is null) return;
        var publisher = workbookPublisher;
        var group = pages ?? [this];
        var failed = new Dictionary<DocumentCreationViewModel, WorkflowCheckpoint>();
        try
        {
            await Task.Run(() => publisher.RecoverAsync(_scope, _sourceFilePath, async item =>
            {
                var page = group.SingleOrDefault(p => p.TargetSheetName == item.Draft.Template.TargetSheetName);
                // Unselected members use their persisted draft and binding, never the visible sheet's inputs.
                var owner = page ?? this;
                if (owner._scope != item.Draft.Scope || owner._settings.MemoryUserId != _scope.UserId ||
                    item.Publication?.ConnectionHash != owner.ConnectionHash() ||
                    !(page is null ? owner.CanRecoverUnselected(item) : owner.MatchesWorkflow(item))) return;
                try
                {
                    var state = await publisher.LearnAsync(item, owner._settings.GetProcessingMode(),
                        saved => owner.LearnSavedAsync(saved, token), automatic: true, token);
                    if (state == WorkbookLearningState.Failed && page is not null) failed.TryAdd(page, item);
                }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    MemoryDiagnostics.RecordExportFailure(error, owner._settings.UseChatGpt);
                    if (page is not null) failed.TryAdd(page, item);
                }
            }, token), token);
            foreach (var (page, item) in failed)
            {
                if (token.IsCancellationRequested || page.IsBusy || page._draft is not null || page._completedCheckpoint is not null) continue;
                page._completedCheckpoint = item;
                page.CanRetryLearning = true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { System.Diagnostics.Trace.TraceWarning("Workbook recovery failed ({0}).", error.GetType().Name); }
    }

    private string ConnectionHash()
    {
        var identity = _settings.UseChatGpt
            ? "chatgpt:" + _settings.ChatGptRegistration?.Subject
            : "api:" + _settings.GetOptions().Endpoint.AbsoluteUri;
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)));
    }

    private bool CanRecoverUnselected(WorkflowCheckpoint item) => _workflow is TemplateCreationWorkflow template
        ? item.Draft.TemplateContext?.DocumentId == template.Selection.DocumentId
        : item.Draft.TemplateContext is null;

    private bool MatchesWorkflow(WorkflowCheckpoint item) => _workflow is TemplateCreationWorkflow template
        ? item.Draft.TemplateContext is { } context && context.RegistrationId == template.Selection.TemplateId &&
            context.DocumentId == template.Selection.DocumentId && context.Version == template.Version.Number &&
            context.Period == template.Selection.Period
        : item.Draft.TemplateContext is null;

    private Task LearnSavedAsync(WorkflowCheckpoint checkpoint, CancellationToken token) =>
        _workflow.LearnExportAsync(checkpoint, checkpoint.Draft.MemoryInstructions, token);

    private async Task ExportWorkbookAsync(string path, IReadOnlyList<DocumentCreationViewModel> group)
    {
        var reviews = group.Select(page => new SheetReview(page._draft!, page.GeneratedFields
            .Where(field => field.IsApproved).Select(field => field.ToApprovedField()).ToArray(), page.ConnectionHash())).ToArray();
        var completed = await workbookPublisher!.PublishAsync(reviews, path, destination =>
        {
            foreach (var page in group) page.OutputFilePath = destination;
        });
        await CompletePagesAsync(group, completed);
    }

    private async Task CompletePagesAsync(IReadOnlyList<DocumentCreationViewModel> group, IReadOnlyList<WorkflowCheckpoint> completed)
    {
        for (int index = 0; index < group.Count; index++)
        {
            var page = group[index];
            page.OutputFilePath = completed[index].OutputFilePath!;
            page._completedCheckpoint = completed[index];
            page.ExportCommand.NotifyCanExecuteChanged();
            page.StatusMessage = UiText.Get("Message.051");
        }

        // All sheets are durable now. Closing can interrupt learning and leave recovery to the next open.
        using var learning = workbookLearning = new CancellationTokenSource();
        try
        {
            var failed = new List<string>();
            foreach (var page in group)
            {
                if (learning.IsCancellationRequested) return;
                var checkpoint = page._completedCheckpoint!;
                if (!checkpoint.EmptyReviewConfirmed && !await page.LearnMemoryAsync(checkpoint, learning.Token))
                    failed.Add(page.TargetSheetName);
            }
            if (failed.Count > 0) StatusMessage = UiText.Format("Sheets.MemoryFailed", string.Join("、", failed));
        }
        finally { workbookLearning = null; }
    }
}

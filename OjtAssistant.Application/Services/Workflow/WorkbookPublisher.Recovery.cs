using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Application.Services.Workflow;

public enum WorkbookLearningState { Pending, Succeeded, Failed, NotRequired }

public sealed partial class WorkbookPublisher
{
    private static bool SamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

    private async Task<List<WorkflowCheckpoint>> LoadGroupAsync(MemoryScope scope, IEnumerable<Guid> ids, CancellationToken token)
    {
        var result = new List<WorkflowCheckpoint>();
        foreach (var id in ids)
        {
            var item = await recovery.Checkpoints.LoadAsync(scope, id, token);
            if (item is null || item.Draft.Scope != scope || item.Draft.Id != id)
                throw new InvalidDataException("Unknown workbook member.");
            result.Add(item);
        }
        return result;
    }

    private async Task<IReadOnlyList<WorkflowCheckpoint>> FinishAsync(IReadOnlyList<WorkflowCheckpoint> items,
        string destination, CancellationToken token)
    {
        if (items.Count < 2) throw new InvalidDataException("Incomplete workbook publication.");
        var first = items[0];
        var ids = items.Select(c => c.Draft.Id).Order().ToArray();
        var hash = first.IsCompleted ? first.PublishedOutputHash : first.PendingOutputHash;
        if (ids.Distinct().Count() != items.Count || hash is null ||
            first.Publication is not { } group || group.Id == Guid.Empty ||
            items.Select(c => c.Draft.Template.TargetSheetName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Count ||
            items.Any(c => c.Publication?.Id != group.Id || c.Publication.ConnectionHash != group.ConnectionHash ||
                !c.Publication.Members.SequenceEqual(ids) ||
                c.OutputFilePath is null || !SamePath(c.OutputFilePath, destination) ||
                !SamePath(first.Draft.SourceFilePath, c.Draft.SourceFilePath) ||
                c.Draft.SourceFileHash != first.Draft.SourceFileHash ||
                (c.IsCompleted ? c.PublishedOutputHash : c.PendingOutputHash) != hash) ||
            SamePath(first.Draft.SourceFilePath, destination))
            throw new InvalidDataException("Inconsistent workbook publication.");

        // Keep the verified file read-only until every member is committed.
        using var guard = File.Open(destination, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (await DocumentWorkflowService.CalculateHashAsync(destination, token) != hash)
            throw new InvalidDataException("Published workbook changed.");
        var result = new List<WorkflowCheckpoint>();
        foreach (var item in items)
            result.Add(await recovery.RecoverPublishedExportAsync(item, token)
                ?? throw new InvalidDataException("出力ファイルを確認できませんでした。"));
        return result;
    }

    public async Task RecoverAsync(MemoryScope scope, string source,
        Func<WorkflowCheckpoint, Task> resumeLearning, CancellationToken token = default)
    {
        var jobs = await recovery.Checkpoints.ListAsync(scope, token);
        foreach (var group in jobs.Where(c => c.Publication is not null &&
            string.Equals(c.Draft.SourceFilePath, source, StringComparison.OrdinalIgnoreCase)).GroupBy(c => c.Publication!.Id))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var first = group.First();
                if (!File.Exists(first.OutputFilePath)) continue;
                var current = await LoadGroupAsync(scope, first.Publication!.Members, token);
                if (current.Count != group.Count() || current.Any(c => c.Publication?.Id != group.Key)) continue;
                var completed = await FinishAsync(current, first.OutputFilePath, token);
                foreach (var item in completed)
                {
                    token.ThrowIfCancellationRequested();
                    try { await resumeLearning(item); }
                    catch (Exception ex) when (!token.IsCancellationRequested) { Report(ex); }
                }
            }
            catch (Exception ex) when (!token.IsCancellationRequested) { Report(ex); }
        }

        static void Report(Exception ex) =>
            System.Diagnostics.Trace.TraceWarning("Workbook recovery deferred ({0}).", ex.GetType().Name);
    }

    public async Task<WorkbookLearningState> LearnAsync(WorkflowCheckpoint item, MemoryProcessingMode mode,
        Func<WorkflowCheckpoint, Task> learn, bool automatic = false, CancellationToken token = default)
    {
        var draft = item.Draft;
        var scope = draft.Scope;
        await using var lease = await ((IMemoryAnalysisLock)store).AcquireAnalysisLockAsync(scope,
            "workbook-learning:" + draft.Id, token);
        var saved = await recovery.Checkpoints.LoadAsync(scope, draft.Id, token);
        if (saved is not { IsCompleted: true, Publication: not null, PublishedOutputHash: not null } ||
            saved.Draft.Scope != scope || saved.Draft.Id != draft.Id || saved.Publication.Id != item.Publication?.Id ||
            saved.Publication.ConnectionHash != item.Publication.ConnectionHash ||
            !saved.Publication.Members.SequenceEqual(item.Publication.Members))
            throw new InvalidDataException("Invalid workbook checkpoint.");
        var context = saved.Draft.TemplateContext;
        if (saved.EmptyReviewConfirmed || context is null && saved.Draft.WeeklyProcessingMode is null ||
            context is not null &&
            !MemoryAccessPolicy.CanProcess(context.ProcessingMode, context.AllowExternalProcessing))
            return WorkbookLearningState.NotRequired;
        var sourceId = context is null ? WeeklyHistoryMemoryService.ExportId(draft.Id) : TemplateExportMemoryLearner.ExportId(draft.Id);
        var snapshot = await store.LoadAsync(scope, token);
        if (snapshot is not null && snapshot.Scope != scope) throw new UnauthorizedAccessException();
        if (snapshot?.Analyses.Any(a => a.SourceId == sourceId) == true) return WorkbookLearningState.Succeeded;
        if ((context?.ProcessingMode ?? saved.Draft.WeeklyProcessingMode) != mode) return WorkbookLearningState.Pending;
        if (automatic && saved.LearningFailed) return WorkbookLearningState.Failed;
        using var guard = File.Open(saved.OutputFilePath!, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (await DocumentWorkflowService.CalculateHashAsync(saved.OutputFilePath!, token) != saved.PublishedOutputHash)
            throw new InvalidDataException("Published workbook changed.");
        if (context is not null) await templates.ValidateBindingAsync(saved.Draft, token);
        token.ThrowIfCancellationRequested();
        try { await learn(saved); }
        catch (Exception) when (!token.IsCancellationRequested)
        {
            if (!saved.LearningFailed)
                await recovery.Checkpoints.SaveAsync(saved with { LearningFailed = true, Revision = checked(saved.Revision + 1) },
                    saved.Revision, CancellationToken.None);
            throw;
        }
        if (saved.LearningFailed)
            await recovery.Checkpoints.SaveAsync(saved with { LearningFailed = false, Revision = checked(saved.Revision + 1) },
                saved.Revision, CancellationToken.None);
        return WorkbookLearningState.Succeeded;
    }
}

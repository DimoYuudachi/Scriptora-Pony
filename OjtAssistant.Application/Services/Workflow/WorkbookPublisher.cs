using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Writing;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Application.Services.Workflow;

public sealed record SheetReview(WorkflowDraft Draft, IReadOnlyList<ApprovedFieldValue> Fields, string? ConnectionHash = null);

public sealed partial class WorkbookPublisher(WorkflowRecoveryService recovery, TemplateDocumentWorkflow templates,
    IMemoryStore store, SpreadsheetWritePlanner planner, ISpreadsheetWriter writer)
{
    public async Task<IReadOnlyList<WorkflowCheckpoint>> PublishAsync(IReadOnlyList<SheetReview> sheets,
        string path, Action<string> published, CancellationToken token = default)
    {
        if (sheets.Count < 2 || sheets.Select(sheet => sheet.Draft.Id).Distinct().Count() != sheets.Count)
            throw new InvalidDataException("異なる下書きを選択してください。");
        var scope = sheets[0].Draft.Scope;
        var destination = Path.GetFullPath(path);
        var ids = sheets.Select(sheet => sheet.Draft.Id).Order().ToArray();
        if (sheets.Any(sheet => sheet.Draft.Scope != scope)) throw new UnauthorizedAccessException();
        var connection = sheets[0].ConnectionHash;
        if (sheets.Any(s => s.ConnectionHash != connection)) throw new UnauthorizedAccessException();
        var staging = Path.Combine(Path.GetDirectoryName(destination)!, $".scriptora-{Guid.NewGuid():N}.xlsx");
        var locks = store as IMemoryAnalysisLock ?? throw new InvalidOperationException("Export lock unavailable.");
        var leases = new Stack<IAsyncDisposable>();
        try
        {
            foreach (var id in ids)
                leases.Push(await locks.AcquireAnalysisLockAsync(scope, "template-export:" + id, token));

            var existing = await LoadGroupAsync(scope, sheets.Select(s => s.Draft.Id), token);
            if (File.Exists(destination))
            {
                if (existing.Any(c => c.Publication is null)) throw new IOException("別のファイル名を指定してください。");
                foreach (var (sheet, saved) in sheets.Zip(existing))
                {
                    var draft = saved.Draft;
                    var fields = draft.TemplateContext is null ? sheet.Fields : TemplateDraftReview.Approve(draft,
                        sheet.Fields.Select(f => new TemplateReviewChoice(f.FieldId, f.Value)).ToArray());
                    if (saved.Publication!.ConnectionHash != connection ||
                        draft.Template.TargetSheetName != sheet.Draft.Template.TargetSheetName ||
                        draft.SourceFileHash != sheet.Draft.SourceFileHash || !SamePath(draft.SourceFilePath, sheet.Draft.SourceFilePath) ||
                        !fields.SequenceEqual(saved.ApprovedFields))
                        throw new InvalidDataException("Published review differs.");
                }
                return await FinishAsync(existing, destination, token);
            }
            if (existing.Any(c => c.IsCompleted || c.PendingOutputHash is not null &&
                (File.Exists(c.OutputFilePath) || c.Publication is { } prior &&
                    (!prior.Members.SequenceEqual(ids) || !SamePath(c.OutputFilePath!, destination)))))
                throw new InvalidOperationException("出力済みの下書きです。");

            var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var plans = new List<SpreadsheetWritePlan>();
            var reviews = new List<WorkflowCheckpoint>();
            foreach (var sheet in sheets)
            {
                var requested = sheet.Draft;
                var current = requested.TemplateContext is null
                    ? await recovery.ResumeAsync(scope, requested.Id, token)
                    : await templates.ResumeAsync(scope, requested.Id, token);
                var draft = current.Draft;
                if (draft.Scope != scope || draft.Id != requested.Id ||
                    (draft.TemplateContext is null) != (requested.TemplateContext is null) ||
                    draft.Template.TargetSheetName != requested.Template.TargetSheetName ||
                    !SamePath(draft.SourceFilePath, requested.SourceFilePath) || draft.SourceFileHash != requested.SourceFileHash ||
                    !targets.Add(draft.Template.TargetSheetName) ||
                    (plans.Count > 0 && (draft.SourceFileHash != plans[0].SourceFileHash ||
                        !Path.GetFullPath(draft.SourceFilePath).Equals(Path.GetFullPath(plans[0].SourceFilePath), StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidDataException("同じブックの異なるシートを選択してください。");
                if (current.IsCompleted || current.PendingOutputHash is not null && File.Exists(current.OutputFilePath))
                    throw new InvalidOperationException("出力済みの下書きです。");
                var fields = draft.TemplateContext is null ? sheet.Fields : TemplateDraftReview.Approve(draft,
                    sheet.Fields.Select(field => new TemplateReviewChoice(field.FieldId, field.Value)).ToArray());
                var plan = await DocumentWorkflowService.CreatePlanAsync(planner, new WorkflowExportRequest
                {
                    Scope = scope, Draft = draft, ApprovedFields = fields, OutputFilePath = staging,
                    EmptyReviewConfirmed = draft.TemplateContext is not null && fields.Count == 0
                }, token);
                if (plan.Operations.Count != fields.Count || plan.Operations.Any(op => op.SheetName != draft.Template.TargetSheetName))
                    throw new InvalidDataException("シートの出力内容が正しくありません。");
                plans.Add(plan);
                reviews.Add(current with { ApprovedFields = fields });
            }

            var operations = plans.SelectMany(plan => plan.Operations).ToArray();
            var result = await writer.WriteAsync(plans[0] with
            {
                Operations = operations, CopyWithoutChanges = operations.Length == 0
            }, token);
            if (result.WrittenCellCount != operations.Length) throw new InvalidDataException("書き込み件数が一致しません。");

            // 全シートの復旧情報を保存してから、一度だけ公開する。
            var publication = new WorkbookPublication(Guid.NewGuid(), ids, connection);
            var pending = new List<WorkflowCheckpoint>();
            foreach (var review in reviews)
            {
                var saved = await recovery.SaveReviewAsync(scope, review.Draft.Id, review.Revision, review.ApprovedFields, token);
                pending.Add(await recovery.PrepareExportAsync(saved with { Publication = publication }, destination,
                    result with { WrittenCellCount = saved.ApprovedFields.Count }, token));
            }
            if (pending.Any(c => c.PendingOutputHash != pending[0].PendingOutputHash) ||
                await DocumentWorkflowService.CalculateHashAsync(plans[0].SourceFilePath, token) != plans[0].SourceFileHash)
                throw new InvalidDataException("Workbook changed during publication.");
            token.ThrowIfCancellationRequested();
            File.Move(staging, destination, overwrite: false);
            published(destination);
            return await FinishAsync(pending, destination, CancellationToken.None);
        }
        finally
        {
            try { File.Delete(staging); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Staged workbook cleanup failed ({0}).", error.GetType().Name);
            }
            while (leases.TryPop(out var lease)) await lease.DisposeAsync();
        }
    }
}

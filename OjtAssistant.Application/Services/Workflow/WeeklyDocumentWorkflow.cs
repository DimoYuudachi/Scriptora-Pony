using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Application.Services.Workflow;

/// <summary>Coordinates workbook analysis, draft generation, and crash-safe publication.</summary>
public sealed class WeeklyDocumentWorkflow(
    IDocumentWorkflowService documents,
    ISpreadsheetReader reader,
    ITemplateAnalysisCache templates,
    WorkflowRecoveryService recovery,
    IWorkflowCheckpointStore checkpoints,
    WeeklyHistoryMemoryService? history = null)
{
    public async Task<WorkflowDraft?> GenerateAsync(MemoryScope scope, string path, string sheet, DateOnly date,
        IReadOnlyList<string> work, string instructions, MemoryProcessingMode processingMode,
        Action synchronizing, Action generating, CancellationToken token)
    {
        var hash = await DocumentWorkflowService.CalculateHashAsync(path, token);
        var document = await Task.Run(() => reader.Read(path), token);
        if (hash != await DocumentWorkflowService.CalculateHashAsync(path, token))
            throw new InvalidDataException("元のファイルが変更されています。ファイルを選び直してください。");

        if (history is not null)
        {
            synchronizing();
            await Task.Run(async () =>
            {
                await history.RecoverExportsAsync(scope, path, date, checkpoints, reader, token);
                await history.SynchronizeAsync(document, path, date, scope, token);
            }, token);
        }

        var template = await Task.Run(() => WeeklyReportLearner.LearnCachedAsync(document, sheet, scope, templates, token), token);
        token.ThrowIfCancellationRequested();
        var fieldIds = template.GetAllFields().Select(field => field.Id).ToArray();
        if (fieldIds.Length == 0) return null;

        generating();
        var request = new ContentGenerationRequest
        {
            Scope = scope,
            ExpectedSourceHash = hash,
            TemplateId = $"{template.DocumentType}:{sheet}",
            Template = template,
            TargetFieldIds = fieldIds,
            TargetDate = date,
            Facts = work.Select((line, index) => new GenerationFact { Id = $"fact-{index + 1}", Content = line }).ToArray(),
            AdditionalInstructions = instructions,
            ProcessingMode = processingMode,
            MaximumSensitivity = MemorySensitivity.Internal,
            AllowExternalProcessing = processingMode == MemoryProcessingMode.ExternalAi
        };
        return await Task.Run(() => documents.GenerateDraftAsync(path, request, token), token);
    }

    public async Task<WorkflowCheckpoint> ExportAsync(WorkflowDraft draft, IReadOnlyList<ApprovedFieldValue> fields,
        string path, Action<string> published)
    {
        var checkpoint = await recovery.ResumeAsync(draft.Scope, draft.Id);
        checkpoint = await recovery.SaveReviewAsync(draft.Scope, draft.Id, checkpoint.Revision, fields);

        var destination = Path.GetFullPath(path);
        var stagingPath = Path.Combine(Path.GetDirectoryName(destination)!, $".scriptora-{Guid.NewGuid():N}.xlsx");
        try
        {
            var result = await documents.ExportAsync(new WorkflowExportRequest
            {
                Scope = draft.Scope,
                Draft = draft,
                ApprovedFields = fields,
                OutputFilePath = stagingPath
            });
            var pending = await recovery.PrepareExportAsync(checkpoint, destination, result);
            File.Move(stagingPath, destination, overwrite: false);
            published(destination);
            return await recovery.RecoverPublishedExportAsync(pending)
                ?? throw new InvalidDataException("出力ファイルを確認できませんでした。");
        }
        finally
        {
            try { File.Delete(stagingPath); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning("Staged workbook cleanup failed ({0}).", exception.GetType().Name);
            }
        }
    }

    public Task LearnExportAsync(WorkflowCheckpoint checkpoint, IReadOnlyList<string> instructions) =>
        Task.Run(() => (history ?? throw new InvalidOperationException("記憶サービスが設定されていません。"))
            .LearnExportAsync(checkpoint, instructions, reader));
}

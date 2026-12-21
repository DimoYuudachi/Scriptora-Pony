using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Workflow;

namespace OjtAssistant.Application.Services.Workflow;

internal sealed class WorkflowPublisher(IDocumentWorkflowService documents, WorkflowRecoveryService recovery)
{
    public async Task<WorkflowCheckpoint> PublishAsync(WorkflowCheckpoint checkpoint, string path,
        Action<string> published, CancellationToken token = default)
    {
        var destination = Path.GetFullPath(path);
        var stagingPath = Path.Combine(Path.GetDirectoryName(destination)!, $".scriptora-{Guid.NewGuid():N}.xlsx");
        try
        {
            var result = await documents.ExportAsync(new WorkflowExportRequest
            {
                Scope = checkpoint.Draft.Scope, Draft = checkpoint.Draft, ApprovedFields = checkpoint.ApprovedFields,
                EmptyReviewConfirmed = checkpoint.EmptyReviewConfirmed, OutputFilePath = stagingPath
            }, token);
            var pending = await recovery.PrepareExportAsync(checkpoint, destination, result, token);
            token.ThrowIfCancellationRequested();
            File.Move(stagingPath, destination, overwrite: false);
            published(destination);
            return await recovery.RecoverPublishedExportAsync(pending, token)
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
}

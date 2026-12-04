using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Core.Interfaces;

/// <summary>
/// 文書作成ワークフロー
/// </summary>
public interface IDocumentWorkflowService
{
    Task<WorkflowDraft> GenerateDraftAsync(
        string sourceFilePath,
        ContentGenerationRequest request,
        CancellationToken cancellationToken = default);

    Task<SpreadsheetWriteResult> ExportAsync(
        WorkflowExportRequest request,
        CancellationToken cancellationToken = default);
}

using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Application.Services.Workflow;

public interface IDocumentCreationWorkflow
{
    Task<WorkflowDraft?> GenerateAsync(MemoryScope scope, string path, string sheet, DateOnly date,
        IReadOnlyList<string> work, string instructions, MemoryProcessingMode processingMode,
        Action synchronizing, Action generating, CancellationToken token);

    Task<WorkflowCheckpoint> ExportAsync(WorkflowDraft draft, IReadOnlyList<ApprovedFieldValue> fields,
        string path, Action<string> published);

    Task LearnExportAsync(WorkflowCheckpoint checkpoint, IReadOnlyList<string> instructions,
        CancellationToken token = default);
}

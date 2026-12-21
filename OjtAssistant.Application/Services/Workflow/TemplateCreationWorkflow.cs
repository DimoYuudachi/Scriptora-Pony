using OjtAssistant.Application.Services.Generation;
using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Generation;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Templates;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Application.Services.Workflow;

public sealed class TemplateCreationWorkflow(TemplateDocumentSelection selection, TemplateVersion version,
    TemplateDocumentWorkflow documents, TemplateExportMemoryLearner learner) : IDocumentCreationWorkflow
{
    public TemplateDocumentSelection Selection => selection;
    public TemplateVersion Version => version;
    public IReadOnlyDictionary<string, string?> ConfirmedInputs { get; set; } = new Dictionary<string, string?>();
    public Func<IReadOnlyList<TemplatePendingReview>, CancellationToken, Task<IReadOnlyList<TemplateMemoryReviewChoice>>>?
        ReviewHistoryAsync { get; set; }

    public async Task<WorkflowDraft?> GenerateAsync(MemoryScope scope, string path, string sheet, DateOnly date,
        IReadOnlyList<string> work, string instructions, MemoryProcessingMode processingMode,
        Action synchronizing, Action generating, CancellationToken token)
    {
        if (scope != selection.Scope || !string.Equals(Path.GetFullPath(path), Path.GetFullPath(selection.SourcePath),
                StringComparison.OrdinalIgnoreCase) || sheet != selection.TargetSheet)
            throw new InvalidOperationException("The creation request does not match the selected workbook.");
        var memo = new TemplateCurrentFact(null, new GenerationFact { Id = "memo", Content = string.Join("\n", work) });
        return await documents.GenerateAsync(selection, new TemplateDocumentInput([memo],
            ConfirmedInputs, System.Globalization.CultureInfo.CurrentCulture.Name, processingMode,
            MemorySensitivity.Internal, processingMode == MemoryProcessingMode.ExternalAi, instructions), synchronizing,
            generating, ReviewHistoryAsync, token);
    }

    public async Task<WorkflowCheckpoint> ExportAsync(WorkflowDraft draft, IReadOnlyList<ApprovedFieldValue> fields,
        string path, Action<string> published)
    {
        var checkpoint = await documents.ResumeAsync(draft.Scope, draft.Id);
        if (!checkpoint.IsCompleted && checkpoint.PendingOutputHash is null)
            checkpoint = await documents.ApproveAsync(draft.Scope, draft.Id, checkpoint.Revision,
                fields.Select(field => new TemplateReviewChoice(field.FieldId, field.Value)).ToArray());
        checkpoint = await documents.PublishAsync(draft.Scope, draft.Id, checkpoint.Revision, path);
        published(path);
        return checkpoint;
    }

    public Task LearnExportAsync(WorkflowCheckpoint checkpoint, IReadOnlyList<string> instructions,
        CancellationToken token = default) =>
        learner.LearnAsync(checkpoint.Draft.Scope, checkpoint.Draft.Id, token);
}

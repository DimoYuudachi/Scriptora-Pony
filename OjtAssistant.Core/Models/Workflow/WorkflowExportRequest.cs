using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Core.Models.Workflow;

/// <summary>
/// 文書出力要求
/// </summary>
public sealed record WorkflowExportRequest
{
    public required MemoryScope Scope { get; init; }

    public required WorkflowDraft Draft { get; init; }

    public required string OutputFilePath { get; init; }

    public IReadOnlyList<ApprovedFieldValue> ApprovedFields
    {
        get;
        init;
    } = Array.Empty<ApprovedFieldValue>();

    public bool EmptyReviewConfirmed { get; init; }

    public bool AllowOverwriteExistingCells { get; init; }
}

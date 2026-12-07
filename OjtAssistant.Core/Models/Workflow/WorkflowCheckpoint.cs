using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Core.Models.Workflow;

/// <summary>
/// 文書作成処理の復元用チェックポイント
/// </summary>
public sealed record WorkflowCheckpoint
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; }
        = CurrentSchemaVersion;

    public required WorkflowDraft Draft { get; init; }

    public IReadOnlyList<ApprovedFieldValue> ApprovedFields
    {
        get;
        init;
    } = Array.Empty<ApprovedFieldValue>();

    public bool IsCompleted { get; init; }

    public string? OutputFilePath { get; init; }

    public string? PendingOutputHash { get; init; }

    public long Revision { get; init; } = 1;

    public DateTimeOffset UpdatedAt { get; init; }
        = DateTimeOffset.UtcNow;
}

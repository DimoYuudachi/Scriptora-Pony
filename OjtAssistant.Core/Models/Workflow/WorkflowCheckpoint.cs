using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Core.Models.Workflow;

/// <summary>
/// 文書作成処理の復元用チェックポイント
/// </summary>
public sealed record WorkflowCheckpoint
{
    public const int LegacySchemaVersion = 1;
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; init; }
        = LegacySchemaVersion;

    public required WorkflowDraft Draft { get; init; }

    public IReadOnlyList<ApprovedFieldValue> ApprovedFields
    {
        get;
        init;
    } = Array.Empty<ApprovedFieldValue>();

    public bool IsCompleted { get; init; }

    public string? OutputFilePath { get; init; }

    public string? PendingOutputHash { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PublishedOutputHash { get; init; }

    public long Revision { get; init; } = 1;

    public DateTimeOffset UpdatedAt { get; init; }
        = DateTimeOffset.UtcNow;
}

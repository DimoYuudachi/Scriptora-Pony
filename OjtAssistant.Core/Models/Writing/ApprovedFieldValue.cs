using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Core.Models.Writing;

/// <summary>
/// ユーザーが承認した項目の値
/// </summary>
public sealed record ApprovedFieldValue
{
    public required string FieldId { get; init; }

    public required string Value { get; init; }

    public required CellPosition Position { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? EvidenceId { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ApprovalFingerprint { get; init; }
}

namespace OjtAssistant.Core.Models.Generation;

/// <summary>
/// AIによって生成された項目の値
/// </summary>
public sealed record GeneratedFieldValue
{
    public required string FieldId { get; init; }

    public required string Value { get; init; }

    public IReadOnlyList<string> EvidenceIds
    {
        get;
        init;
    } = Array.Empty<string>();

    public string? Reason { get; init; }

    public bool HasEvidence => EvidenceIds.Count > 0;
}

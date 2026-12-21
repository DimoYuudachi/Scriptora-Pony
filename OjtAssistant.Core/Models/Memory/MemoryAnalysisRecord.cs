namespace OjtAssistant.Core.Models.Memory;

/// <summary>Content-addressed completion marker, committed atomically with the memories it produced.</summary>
public sealed record MemoryAnalysisRecord
{
    public required string SourceId { get; init; }
    public required string ContentHash { get; init; }
    public required string AnalyzerVersion { get; init; }
    public string? DocumentId { get; init; }
    public string? InputHash { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DependencyHash { get; init; }
    public DateOnly? RecordDate { get; init; }
    public int Revision { get; init; } = 1;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<Guid> EntryIds { get; init; } = Array.Empty<Guid>();
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TemplateMemorySource? TemplateSource { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public MemoryMigrationLink? Migration { get; init; }
}

namespace OjtAssistant.Core.Models.Memory;

public enum TemplateMemoryKind { HistoricalEvent, StableFact, WritingStyle, FieldRule }

public enum TemplateMemoryUse { StableFact, WritingStyle, FieldRule }

public sealed record TemplateMemoryGrant(TemplateMemoryUse Use, DateTimeOffset ApprovedAt, DateTimeOffset? ExpiresAt = null);

public sealed record TemplateMemoryInfo(
    TemplateMemoryKind Kind,
    string FieldId,
    int TemplateVersion,
    string CompatibilityHash,
    TemplateMemoryGrant? Grant = null)
{
    public bool Supports(TemplateMemoryUse use) => (Kind, use) is
        (TemplateMemoryKind.StableFact, TemplateMemoryUse.StableFact) or
        (TemplateMemoryKind.WritingStyle, TemplateMemoryUse.WritingStyle) or
        (TemplateMemoryKind.FieldRule, TemplateMemoryUse.FieldRule);
}

public sealed record TemplateMemorySource(Guid TemplateId, string SheetName, string ObserverId);

public sealed record MemoryMigrationLink(
    Guid BatchId, Guid TemplateId, Guid LegacyEntryId, string LegacySourceId, string LegacyContentHash,
    int LegacySourceRevision, int LegacyEntryRevision);

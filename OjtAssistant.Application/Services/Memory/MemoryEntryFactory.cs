using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Memory;

internal static class MemoryEntryFactory
{
    internal static MemoryEntry FromCandidate(MemoryScope scope, MemoryCandidate candidate) => new()
    {
        Scope = scope,
        Title = candidate.Title,
        Content = candidate.Content,
        Source = MemorySource.AiInference,
        Status = MemoryStatus.PendingReview,
        Category = candidate.Kind switch
        {
            MemoryCandidateKind.UserPreference => MemoryCategory.Preference,
            MemoryCandidateKind.WritingRule => MemoryCategory.TemplateRule,
            MemoryCandidateKind.BusinessKnowledge => MemoryCategory.BusinessKnowledge,
            MemoryCandidateKind.CorrectionExperience => MemoryCategory.Feedback,
            MemoryCandidateKind.TaskBackground => MemoryCategory.Task,
            _ => throw new ArgumentOutOfRangeException(nameof(candidate), candidate.Kind, null)
        }
    };
}

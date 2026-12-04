using System.Text;
using OjtAssistant.Core.Models.Memory;

namespace OjtAssistant.Application.Services.Memory;

/// <summary>
/// メモリの関連度を計算する
/// </summary>
public sealed class MemoryRelevanceScorer
{
    public int Calculate(
        MemoryEntry entry,
        MemoryContextRequest request)
    {
        ArgumentNullException.ThrowIfNull(entry);

        ArgumentNullException.ThrowIfNull(request);

        var score = GetCategoryWeight(entry.Category);

        if (entry.Scope == request.Scope)
        {
            score += 20;
        }

        if (request.PreferredCategories.Contains(
            entry.Category))
        {
            score += 30;
        }

        var keywords = request.Keywords
            .Where(keyword =>
                !string.IsNullOrWhiteSpace(keyword))
            .Select(Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var title = Normalize(entry.Title);

        var content = Normalize(entry.Content);

        var tags = entry.Tags
            .Select(Normalize)
            .ToArray();

        foreach (var keyword in keywords)
        {
            if (title.Contains(
                keyword,
                StringComparison.OrdinalIgnoreCase))
            {
                score += 30;
            }

            if (content.Contains(
                keyword,
                StringComparison.OrdinalIgnoreCase))
            {
                score += 15;
            }

            if (tags.Any(tag => tag.Contains(
                keyword,
                StringComparison.OrdinalIgnoreCase)))
            {
                score += 25;
            }
        }

        var taskDescription =
            Normalize(request.TaskDescription);

        if (title.Length >= 2 &&
            taskDescription.Contains(
                title,
                StringComparison.OrdinalIgnoreCase))
        {
            score += 30;
        }

        return score;
    }

    private static int GetCategoryWeight(
        MemoryCategory category)
    {
        return category switch
        {
            MemoryCategory.Preference => 40,

            MemoryCategory.Feedback => 40,

            MemoryCategory.TemplateRule => 35,

            MemoryCategory.Decision => 30,

            MemoryCategory.Task => 25,

            MemoryCategory.BusinessKnowledge => 20,

            MemoryCategory.Profile => 15,

            MemoryCategory.HistoricalFact => 10,

            _ => 0
        };
    }

    private static string Normalize(string value)
    {
        return value
            .Normalize(NormalizationForm.FormKC)
            .Trim();
    }
}

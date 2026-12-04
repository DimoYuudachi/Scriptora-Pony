using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Memory;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemoryRelevanceScorerTests
{
    private readonly MemoryRelevanceScorer _scorer =
        new();

    private readonly MemoryScope _scope =
        new("user001", "ojt");

    private MemoryContextRequest CreateRequest()
    {
        return new MemoryContextRequest
        {
            Scope = _scope,

            TaskDescription = "SQLの学習報告",

            Keywords = new[] { "SQL" }
        };
    }

    private MemoryEntry CreateEntry()
    {
        return new MemoryEntry
        {
            Scope = _scope,

            Title = "学習内容",

            Content = "技術学習を実施した。",

            Category = MemoryCategory.HistoricalFact
        };
    }

    [Fact]
    public void Calculate_PrioritizesKeywordMatch()
    {
        var entry = CreateEntry();

        var matched = entry with
        {
            Content = "SQLを学習した。"
        };

        var request = CreateRequest();

        Assert.True(
            _scorer.Calculate(matched, request) >
            _scorer.Calculate(entry, request));
    }

    [Fact]
    public void Calculate_PrioritizesFeedback()
    {
        var entry = CreateEntry();

        var feedback = entry with
        {
            Category = MemoryCategory.Feedback
        };

        var request = CreateRequest();

        Assert.True(
            _scorer.Calculate(feedback, request) >
            _scorer.Calculate(entry, request));
    }

    [Fact]
    public void Calculate_NormalizesFullWidthCharacters()
    {
        var entry = CreateEntry() with
        {
            Content = "ＳＱＬを学習した。"
        };

        var normalized = entry with
        {
            Content = "SQLを学習した。"
        };

        var request = CreateRequest();

        Assert.Equal(
            _scorer.Calculate(normalized, request),
            _scorer.Calculate(entry, request));
    }

    [Fact]
    public void Calculate_IgnoresDuplicateKeywords()
    {
        var entry = CreateEntry() with
        {
            Content = "SQLを学習した。"
        };

        var request = CreateRequest();

        var duplicate = request with
        {
            Keywords = new[]
            {
                "SQL", "sql", "ＳＱＬ"
            }
        };

        Assert.Equal(
            _scorer.Calculate(entry, request),
            _scorer.Calculate(entry, duplicate));
    }

    [Fact]
    public void Calculate_PrioritizesPreferredCategory()
    {
        var entry = CreateEntry();

        var request = CreateRequest();

        var preferred = request with
        {
            PreferredCategories = new[]
            {
                MemoryCategory.HistoricalFact
            }
        };

        Assert.True(
            _scorer.Calculate(entry, preferred) >
            _scorer.Calculate(entry, request));
    }

    [Fact]
    public void Calculate_PrioritizesMatchingWorkspace()
    {
        var entry = CreateEntry();

        var shared = entry with
        {
            Scope = new MemoryScope(
                "user001", "shared")
        };

        var request = CreateRequest();

        Assert.True(
            _scorer.Calculate(entry, request) >
            _scorer.Calculate(shared, request));
    }
}

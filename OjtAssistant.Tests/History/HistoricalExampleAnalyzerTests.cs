using OjtAssistant.Application.Services.History;
using OjtAssistant.Core.Models.History;
using OjtAssistant.Core.Models.Memory;
using Xunit;

namespace OjtAssistant.Tests.History;

public sealed class HistoricalExampleAnalyzerTests
{
    private readonly HistoricalExampleAnalyzer _analyzer =
        new();

    private readonly MemoryScope _scope =
        new("user001", "workspace");

    private readonly DateOnly _targetDate =
        new(2026, 12, 1);

    private HistoricalExample CreateExample(
        string value = "SQLを学習した。")
    {
        return new HistoricalExample
        {
            Scope = _scope,

            TemplateId = "template001",

            DocumentId = Guid.NewGuid().ToString("N"),

            RecordDate = _targetDate.AddDays(-7),

            Sensitivity = MemorySensitivity.Internal,

            Fields = new[]
            {
                new HistoricalFieldValue
                {
                    FieldId = "achievement",

                    FieldName = "成果",

                    Value = value
                }
            }
        };
    }

    private HistoricalAnalysisRequest CreateRequest(
        params HistoricalExample[] examples)
    {
        return new HistoricalAnalysisRequest
        {
            Scope = _scope,

            TemplateId = "template001",

            TargetDate = _targetDate,

            Examples = examples
        };
    }

    [Fact]
    public void Analyze_ReturnsEmptyWithoutExamples()
    {
        var result = _analyzer.Analyze(
            CreateRequest());

        Assert.Empty(result.Examples);

        Assert.Empty(result.FieldStatistics);

        Assert.Equal(0, result.AnalyzedExampleCount);
    }

    [Fact]
    public void Analyze_ReturnsEligibleExample()
    {
        var example = CreateExample();

        var result = _analyzer.Analyze(
            CreateRequest(example));

        var actual = Assert.Single(result.Examples);

        Assert.Equal(example.Id, actual.Id);

        Assert.Equal(
            example.Fields[0].Value,
            actual.Fields[0].Value);
    }

    [Fact]
    public void Analyze_ExcludesDifferentUser()
    {
        var example = CreateExample() with
        {
            Scope = new MemoryScope(
                "user002", "workspace")
        };

        var result = _analyzer.Analyze(
            CreateRequest(example));

        Assert.Empty(result.Examples);
    }

    [Fact]
    public void Analyze_ExcludesDifferentWorkspace()
    {
        var example = CreateExample() with
        {
            Scope = new MemoryScope(
                "user001", "other")
        };

        var result = _analyzer.Analyze(
            CreateRequest(example));

        Assert.Empty(result.Examples);
    }

    [Fact]
    public void Analyze_ExcludesDifferentTemplate()
    {
        var example = CreateExample() with
        {
            TemplateId = "template002"
        };

        var result = _analyzer.Analyze(
            CreateRequest(example));

        Assert.Empty(result.Examples);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(7)]
    public void Analyze_ExcludesCurrentAndFutureExamples(
        int days)
    {
        var example = CreateExample() with
        {
            RecordDate = _targetDate.AddDays(days)
        };

        var result = _analyzer.Analyze(
            CreateRequest(example));

        Assert.Empty(result.Examples);
    }

    [Fact]
    public void Analyze_FiltersTargetFields()
    {
        var example = CreateExample() with
        {
            Fields = new[]
            {
                new HistoricalFieldValue
                {
                    FieldId = "achievement",

                    FieldName = "成果",

                    Value = "SQLを学習した。"
                },

                new HistoricalFieldValue
                {
                    FieldId = "issue",

                    FieldName = "課題",

                    Value = "理解不足"
                }
            }
        };

        var request = CreateRequest(example) with
        {
            TargetFieldIds = new[]
            {
                "achievement"
            }
        };

        var result = _analyzer.Analyze(request);

        var field = Assert.Single(
            result.Examples[0].Fields);

        Assert.Equal(
            "achievement", field.FieldId);

        Assert.Single(result.FieldStatistics);
    }

    [Fact]
    public void Analyze_CalculatesFieldStatistics()
    {
        var request = CreateRequest(
            CreateExample("12345"),

            CreateExample("1234567890"),

            CreateExample(""));

        var result = _analyzer.Analyze(request);

        var statistics = Assert.Single(
            result.FieldStatistics);

        Assert.Equal(3, statistics.TotalExampleCount);

        Assert.Equal(2, statistics.FilledExampleCount);

        Assert.Equal(7.5, statistics.AverageLength);

        Assert.Equal(5, statistics.MinimumLength);

        Assert.Equal(10, statistics.MaximumLength);

        Assert.Equal(
            2.0 / 3.0,
            statistics.FillRate,
            precision: 6);
    }

    [Fact]
    public void Analyze_HandlesEmptyFieldValues()
    {
        var result = _analyzer.Analyze(
            CreateRequest(
                CreateExample(""),
                CreateExample("   ")));

        var statistics = Assert.Single(
            result.FieldStatistics);

        Assert.Equal(0, statistics.FilledExampleCount);

        Assert.Equal(0, statistics.AverageLength);

        Assert.Equal(0, statistics.FillRate);
    }

    [Fact]
    public void Analyze_PrioritizesRelevantExamples()
    {
        var request = CreateRequest(
            CreateExample("Javaを学習した。"),

            CreateExample("SQLを学習した。")) with
        {
            Keywords = new[] { "SQL" },

            MaximumExamples = 1
        };

        var result = _analyzer.Analyze(request);

        var example = Assert.Single(result.Examples);

        Assert.Equal(
            "SQLを学習した。",
            example.Fields[0].Value);
    }

    [Fact]
    public void Analyze_NormalizesFullWidthCharacters()
    {
        var request = CreateRequest(
            CreateExample("Javaを学習した。"),

            CreateExample("ＳＱＬを学習した。")) with
        {
            Keywords = new[] { "SQL" },

            MaximumExamples = 1
        };

        var result = _analyzer.Analyze(request);

        Assert.Equal(
            "ＳＱＬを学習した。",
            result.Examples[0].Fields[0].Value);
    }

    [Fact]
    public void Analyze_PrioritizesRecentExamples()
    {
        var older = CreateExample() with
        {
            RecordDate = _targetDate.AddDays(-30)
        };

        var newer = CreateExample() with
        {
            RecordDate = _targetDate.AddDays(-7)
        };

        var request = CreateRequest(
            older, newer) with
        {
            MaximumExamples = 1
        };

        var result = _analyzer.Analyze(request);

        Assert.Equal(
            newer.Id,
            result.Examples[0].Id);
    }

    [Fact]
    public void Analyze_RespectsMaximumExamples()
    {
        var request = CreateRequest(
            CreateExample(),
            CreateExample(),
            CreateExample()) with
        {
            MaximumExamples = 1
        };

        var result = _analyzer.Analyze(request);

        Assert.Single(result.Examples);

        Assert.Equal(3, result.AnalyzedExampleCount);

        Assert.True(result.IsTruncated);

        Assert.Equal(
            3,
            result.FieldStatistics[0].TotalExampleCount);
    }

    [Fact]
    public void Analyze_RemovesDuplicateExamples()
    {
        var example = CreateExample();

        var result = _analyzer.Analyze(
            CreateRequest(example, example));

        Assert.Single(result.Examples);

        Assert.Equal(1, result.AnalyzedExampleCount);
    }

    [Fact]
    public void Analyze_RejectsDuplicateFieldIds()
    {
        var example = CreateExample();

        example = example with
        {
            Fields = new[]
            {
                example.Fields[0],
                example.Fields[0]
            }
        };

        Assert.Throws<InvalidDataException>(
            () => _analyzer.Analyze(
                CreateRequest(example)));
    }

    [Fact]
    public void Analyze_RejectsUnauthorizedExternalProcessing()
    {
        var request = CreateRequest(
            CreateExample()) with
        {
            ProcessingMode =
                MemoryProcessingMode.ExternalAi
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => _analyzer.Analyze(request));
    }

    [Theory]
    [InlineData(MemorySensitivity.Public, true)]
    [InlineData(MemorySensitivity.Internal, true)]
    [InlineData(MemorySensitivity.Confidential, true)]
    [InlineData(MemorySensitivity.Restricted, true)]
    public void Analyze_AppliesExternalSensitivityPolicy(
        MemorySensitivity sensitivity,
        bool expected)
    {
        var example = CreateExample() with
        {
            Sensitivity = sensitivity
        };

        var request = CreateRequest(example) with
        {
            ProcessingMode =
                MemoryProcessingMode.ExternalAi,

            AllowExternalProcessing = true,

            MaximumSensitivity =
                MemorySensitivity.Restricted
        };

        var result = _analyzer.Analyze(request);

        Assert.Equal(
            expected,
            result.Examples.Count == 1);
    }

    [Fact]
    public void Analyze_IncludesFormerlyRestrictedData()
    {
        var example = CreateExample() with
        {
            Sensitivity =
                MemorySensitivity.Restricted
        };

        var request = CreateRequest(example) with
        {
            MaximumSensitivity =
                MemorySensitivity.Restricted
        };

        var result = _analyzer.Analyze(request);

        Assert.Single(result.Examples);
    }

    [Fact]
    public void Analyze_IgnoresLegacyMaximumSensitivity()
    {
        var request = CreateRequest(
            CreateExample()) with
        {
            MaximumSensitivity =
                MemorySensitivity.Public
        };

        var result = _analyzer.Analyze(request);

        Assert.Single(result.Examples);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    public void Analyze_RejectsInvalidExampleLimit(
        int limit)
    {
        var request = CreateRequest() with
        {
            MaximumExamples = limit
        };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => _analyzer.Analyze(request));
    }

    [Fact]
    public void Analyze_SupportsCancellation()
    {
        using var cts =
            new CancellationTokenSource();

        cts.Cancel();

        Assert.Throws<OperationCanceledException>(
            () => _analyzer.Analyze(
                CreateRequest(CreateExample()),
                cts.Token));
    }
}

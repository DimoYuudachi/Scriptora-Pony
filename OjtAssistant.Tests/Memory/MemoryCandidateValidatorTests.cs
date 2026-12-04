using OjtAssistant.Application.Services.Memory;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Models.Workflow;
using OjtAssistant.Tests.Workflow;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemoryCandidateValidatorTests
{
    private readonly MemoryCandidateValidator
        _validator = new();

    private static MemoryExtractionRequest CreateRequest()
    {
        var request =
            WorkflowTestFactory.CreateRequest();

        var generation =
            WorkflowTestFactory.CreateGeneration(
                request);

        var draft = new WorkflowDraft
        {
            Scope = request.Scope,

            TemplateId = request.TemplateId,

            Template = request.Template,

            Generation = generation,

            SourceFilePath = "source.xlsx",

            SourceFileHash = new string('A', 64)
        };

        var exportRequest =
            WorkflowTestFactory.CreateExportRequest(
                draft,
                "output.xlsx");

        return new MemoryExtractionRequest
        {
            Scope = request.Scope,
            Checkpoint = new WorkflowCheckpoint
            {
                Draft = draft,

                IsCompleted = true,

                OutputFilePath = "output.xlsx",

                ApprovedFields =
                    exportRequest.ApprovedFields
            },

            ExplicitInstructions = new[]
            {
                "簡潔な日本語で記載してください。"
            }
        };
    }

    private static MemoryCandidate CreateCandidate()
    {
        return new MemoryCandidate
        {
            Kind =
                MemoryCandidateKind.UserPreference,

            Title = "文章の表現",

            Content = "簡潔な日本語で記載する。",

            Evidence =
                "簡潔な日本語で記載してください。",

            Confidence = 0.95,

            IsExplicitlyStated = true
        };
    }

    private static MemoryExtractionResult CreateResult(
        MemoryExtractionRequest request,
        params MemoryCandidate[] candidates)
    {
        return new MemoryExtractionResult
        {
            Scope = request.Scope,

            SourceDraftId =
                request.Checkpoint.Draft.Id,

            Candidates = candidates
        };
    }

    [Fact]
    public void ValidateResult_AcceptsValidCandidate()
    {
        var request = CreateRequest();

        var candidate = CreateCandidate();

        var result = _validator.ValidateResult(
            request,
            CreateResult(request, candidate));

        Assert.Equal(
            candidate,
            Assert.Single(result.Candidates));
    }

    [Fact]
    public void ValidateResult_AcceptsEmptyCandidates()
    {
        var request = CreateRequest();

        var result = _validator.ValidateResult(
            request,
            CreateResult(request));

        Assert.Empty(result.Candidates);
    }

    [Fact]
    public void ValidateRequest_RejectsIncompleteTask()
    {
        var request = CreateRequest();

        request = request with
        {
            Checkpoint = request.Checkpoint with
            {
                IsCompleted = false
            }
        };

        Assert.Throws<InvalidOperationException>(
            () => _validator.ValidateRequest(request));
    }

    [Fact]
    public void ValidateRequest_RejectsDifferentScope()
    {
        var request = CreateRequest() with
        {
            Scope = new MemoryScope(
                "other-user",
                "workspace")
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => _validator.ValidateRequest(request));
    }

    [Fact]
    public void ValidateResult_RejectsDifferentScope()
    {
        var request = CreateRequest();

        var result = CreateResult(
            request,
            CreateCandidate()) with
        {
            Scope = new MemoryScope(
                "other-user",
                "workspace")
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => _validator.ValidateResult(
                request,
                result));
    }

    [Fact]
    public void ValidateResult_RejectsDifferentDraft()
    {
        var request = CreateRequest();

        var result = CreateResult(
            request,
            CreateCandidate()) with
        {
            SourceDraftId = Guid.NewGuid()
        };

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                result));
    }

    [Fact]
    public void ValidateResult_RemovesDuplicateCandidates()
    {
        var request = CreateRequest();

        var candidate = CreateCandidate();

        var result = _validator.ValidateResult(
            request,
            CreateResult(
                request,
                candidate,
                candidate));

        Assert.Single(result.Candidates);
    }

    [Theory]
    [InlineData(MemoryStatus.Confirmed, true)]
    [InlineData(MemoryStatus.PendingReview, true)]
    [InlineData(MemoryStatus.Archived, false)]
    [InlineData(MemoryStatus.Rejected, false)]
    public void ValidateResult_RemovesExistingMemory(
    MemoryStatus status,
    bool shouldRemove)
    {
        var candidate = CreateCandidate();
        var request = CreateRequest();

        request = request with
        {
            ExistingMemories = new[]
            {
            new MemoryEntry
            {
                Scope = request.Scope,
                Title = candidate.Title,
                Content = candidate.Content,
                Status = status
            }
        }
        };

        var result = _validator.ValidateResult(
            request,
            CreateResult(request, candidate));

        if (shouldRemove)
        {
            Assert.Empty(result.Candidates);
        }
        else
        {
            Assert.Equal(
                candidate,
                Assert.Single(result.Candidates));
        }
    }

    [Fact]
    public void ValidateResult_NormalizesWhitespace()
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Content = "SQL の学習"
        };

        var duplicate = candidate with
        {
            Content = "  SQL   の学習  "
        };

        var result = _validator.ValidateResult(
            request,
            CreateResult(
                request,
                candidate,
                duplicate));

        Assert.Single(result.Candidates);
    }

    [Fact]
    public void ValidateResult_RejectsUnknownKind()
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Kind = (MemoryCandidateKind)999
        };

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                CreateResult(request, candidate)));
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ValidateResult_RejectsInvalidConfidence(
        double confidence)
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Confidence = confidence
        };

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                CreateResult(request, candidate)));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ValidateResult_RejectsEmptyContent(
        string content)
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Content = content
        };

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                CreateResult(request, candidate)));
    }

    [Fact]
    public void ValidateResult_RejectsExcessiveLength()
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Content = new string('A', 4001)
        };

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                CreateResult(request, candidate)));
    }

    [Fact]
    public void ValidateResult_RejectsTooManyCandidates()
    {
        var request = CreateRequest();

        var candidates = Enumerable
            .Repeat(CreateCandidate(), 31)
            .ToArray();

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                CreateResult(request, candidates)));
    }

    [Theory]
    [InlineData("API_KEY=TEST_ONLY_NOT_REAL")]
    [InlineData("password=TEST_ONLY")]
    [InlineData("Bearer TEST_ONLY_TOKEN")]
    [InlineData("sk-test-only-000000000000")]
    [InlineData("-----BEGIN PRIVATE KEY-----")]
    [InlineData("パスワード：TEST_ONLY")]
    public void ValidateResult_RejectsSensitiveContent(
        string content)
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Content = content
        };

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                CreateResult(request, candidate)));
    }

    [Fact]
    public void ValidateResult_RejectsSensitiveEvidence()
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Evidence = "password=TEST_ONLY"
        };

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                CreateResult(request, candidate)));
    }

    [Fact]
    public void ValidateResult_RejectsSensitiveTitle()
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Title = "API_KEY=TEST_ONLY"
        };

        Assert.Throws<InvalidDataException>(
            () => _validator.ValidateResult(
                request,
                CreateResult(request, candidate)));
    }

    [Theory]
    [InlineData("簡潔な日本語で記載してください。", true)]
    [InlineData("SQLの基礎を学習した。", true)]
    [InlineData("SQLの基礎", true)]
    [InlineData("AWSの資格を取得した。", false)]
    public void ValidateResult_ValidatesEvidenceSource(
    string evidence,
    bool expected)
    {
        var request = CreateRequest();

        var candidate = CreateCandidate() with
        {
            Evidence = evidence
        };

        var input = CreateResult(request, candidate);

        if (!expected)
        {
            Assert.Throws<InvalidDataException>(
                () => _validator.ValidateResult(request, input));

            return;
        }

        var result = _validator.ValidateResult(request, input);

        Assert.Equal(
            candidate,
            Assert.Single(result.Candidates));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ValidateRequest_RejectsExistingMemoryFromDifferentScope(
    bool differentUser)
    {
        var request = CreateRequest();

        var otherScope = differentUser
            ? new MemoryScope(
                "other-user",
                request.Scope.WorkspaceId)
            : new MemoryScope(
                request.Scope.UserId,
                "other-workspace");

        request = request with
        {
            ExistingMemories = new[]
            {
            new MemoryEntry
            {
                Scope = otherScope,
                Title = "既存の記憶",
                Content = "記憶の内容",
                Status = MemoryStatus.Confirmed
            }
        }
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => _validator.ValidateRequest(request));
    }
}



using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Validation;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemorySnapshotTests
{
    private static MemoryScope CreateScope()
    {
        return new MemoryScope(
            "user001", "workspace");
    }

    private static MemoryEntry CreateEntry(
        MemoryScope scope)
    {
        return new MemoryEntry
        {
            Scope = scope,

            Title = "入力ルール",

            Content =
                "実施していない作業は記載しない。",

            Category = MemoryCategory.TemplateRule,

            Source = MemorySource.UserInput
        };
    }

    private static TaskCheckpoint CreateCheckpoint(
        MemoryScope scope)
    {
        return new TaskCheckpoint
        {
            Scope = scope,

            TaskId = "weekly-report",

            TaskName = "週次報告書",

            CurrentStage = "review",

            NextAction = "生成結果を確認する。"
        };
    }

    [Fact]
    public void CreateEmpty_ReturnsInitialSnapshot()
    {
        var scope = CreateScope();

        var snapshot =
            MemorySnapshot.CreateEmpty(scope);

        Assert.Equal(scope, snapshot.Scope);

        Assert.Equal(0L, snapshot.Version);

        Assert.Equal(
            MemorySnapshot.CurrentSchemaVersion,
            snapshot.SchemaVersion);

        Assert.Empty(snapshot.Entries);

        Assert.Empty(snapshot.Checkpoints);
    }

    [Fact]
    public void Validate_AcceptsEmptySnapshot()
    {
        var snapshot =
            MemorySnapshot.CreateEmpty(
                CreateScope());

        var validator =
            new MemorySnapshotValidator();

        validator.Validate(snapshot);
    }

    [Fact]
    public void Validate_AcceptsValidSnapshot()
    {
        var scope = CreateScope();

        var entry = CreateEntry(scope);

        var checkpoint = CreateCheckpoint(scope)
            with
        {
            RelatedMemoryIds =
                    new[] { entry.Id }
        };

        var snapshot = new MemorySnapshot
        {
            Scope = scope,

            Entries = new[] { entry },

            Checkpoints = new[] { checkpoint }
        };

        var validator =
            new MemorySnapshotValidator();

        validator.Validate(snapshot);
    }

    [Fact]
    public void Validate_RejectsDifferentUser()
    {
        var scope = CreateScope();

        var entry = CreateEntry(
            new MemoryScope(
                "user002", "workspace"));

        var snapshot = new MemorySnapshot
        {
            Scope = scope,

            Entries = new[] { entry }
        };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void Validate_RejectsDifferentWorkspace()
    {
        var scope = CreateScope();

        var entry = CreateEntry(
            new MemoryScope(
                "user001", "other-workspace"));

        var snapshot = new MemorySnapshot
        {
            Scope = scope,

            Entries = new[] { entry }
        };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void Validate_RejectsDuplicateMemoryIds()
    {
        var scope = CreateScope();

        var entry = CreateEntry(scope);

        var snapshot = new MemorySnapshot
        {
            Scope = scope,

            Entries = new[]
            {
                entry,
                entry with { Title = "別のタイトル" }
            }
        };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void Validate_RejectsDuplicateCheckpointIds()
    {
        var scope = CreateScope();

        var checkpoint = CreateCheckpoint(scope);

        var snapshot = new MemorySnapshot
        {
            Scope = scope,

            Checkpoints = new[]
            {
                checkpoint,
                checkpoint
            }
        };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void Validate_RejectsUnsupportedSchema()
    {
        var snapshot =
            MemorySnapshot.CreateEmpty(
                CreateScope())
            with
            {
                SchemaVersion = 999
            };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void Validate_RejectsNegativeVersion()
    {
        var snapshot =
            MemorySnapshot.CreateEmpty(
                CreateScope())
            with
            {
                Version = -1
            };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void Validate_RejectsInvalidRevision()
    {
        var scope = CreateScope();

        var entry = CreateEntry(scope)
            with
        {
            Revision = 0
        };

        var snapshot = new MemorySnapshot
        {
            Scope = scope,

            Entries = new[] { entry }
        };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void Validate_RejectsMissingMemoryReference()
    {
        var scope = CreateScope();

        var checkpoint = CreateCheckpoint(scope)
            with
        {
            RelatedMemoryIds =
                    new[] { Guid.NewGuid() }
        };

        var snapshot = new MemorySnapshot
        {
            Scope = scope,

            Checkpoints = new[] { checkpoint }
        };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void Validate_RejectsMissingNextAction()
    {
        var scope = CreateScope();

        var checkpoint = CreateCheckpoint(scope)
            with
        {
            NextAction = ""
        };

        var snapshot = new MemorySnapshot
        {
            Scope = scope,

            Checkpoints = new[] { checkpoint }
        };

        var validator =
            new MemorySnapshotValidator();

        Assert.Throws<MemoryValidationException>(
            () => validator.Validate(snapshot));
    }

    [Fact]
    public void MemoryEntry_DefaultsToPendingReview()
    {
        var entry = CreateEntry(CreateScope());

        Assert.Equal(
            MemoryStatus.PendingReview,
            entry.Status);

        Assert.False(entry.IsConfirmed);

        Assert.Equal(
            MemorySensitivity.Internal,
            entry.Sensitivity);
    }

    [Theory]
    [InlineData(CheckpointStatus.InProgress, true)]
    [InlineData(CheckpointStatus.WaitingForUser, true)]
    [InlineData(CheckpointStatus.Completed, false)]
    [InlineData(CheckpointStatus.Cancelled, false)]
    public void Checkpoint_CanResumeDependsOnStatus(
        CheckpointStatus status,
        bool expected)
    {
        var checkpoint =
            CreateCheckpoint(CreateScope())
            with
            {
                Status = status
            };

        Assert.Equal(
            expected,
            checkpoint.CanResume);
    }

    [Fact]
    public void ExportRequest_DefaultsToSafeSettings()
    {
        var request = new MemoryExportRequest
        {
            Snapshot =
                MemorySnapshot.CreateEmpty(
                    CreateScope())
        };

        Assert.False(request.AllowExport);

        Assert.False(request.IncludeCheckpoints);

        Assert.Equal(
            MemorySensitivity.Public,
            request.MaximumSensitivity);

        Assert.Equal(
            MemoryDocumentFormat.Markdown,
            request.Format);
    }
}

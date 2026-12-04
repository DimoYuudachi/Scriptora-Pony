using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Infrastructure.Storage.Memory;
using Xunit;

namespace OjtAssistant.Tests.Memory;

public sealed class MemoryDocumentTests
{
    private readonly MemoryScope _scope =
        new("user001", "workspace");

    private MemoryEntry CreateEntry(
        string content,
        MemorySensitivity sensitivity =
            MemorySensitivity.Public,
        MemoryStatus status =
            MemoryStatus.Confirmed)
    {
        return new MemoryEntry
        {
            Scope = _scope,

            Title = "記載ルール",

            Content = content,

            Category = MemoryCategory.TemplateRule,

            Source = MemorySource.UserInput,

            Sensitivity = sensitivity,

            Status = status
        };
    }

    private MemorySnapshot CreateSnapshot(
        params MemoryEntry[] entries)
    {
        return MemorySnapshot.CreateEmpty(_scope)
            with
        {
            Entries = entries
        };
    }

    [Fact]
    public void Export_RejectsUnauthorizedRequest()
    {
        var exporter =
            new MemoryDocumentExporter();

        var request = new MemoryExportRequest
        {
            Snapshot = CreateSnapshot()
        };

        Assert.Throws<UnauthorizedAccessException>(
            () => exporter.Export(request));
    }

    [Theory]
    [InlineData(MemoryDocumentFormat.Json, ".json")]
    [InlineData(MemoryDocumentFormat.Markdown, ".md")]
    public void Export_ReturnsExpectedFormat(
        MemoryDocumentFormat format,
        string extension)
    {
        var exporter =
            new MemoryDocumentExporter();

        var request = new MemoryExportRequest
        {
            Snapshot = CreateSnapshot(
                CreateEntry("テストデータ")),

            Format = format,

            AllowExport = true
        };

        var document = exporter.Export(request);

        Assert.Equal(format, document.Format);

        Assert.Equal(
            extension, document.FileExtension);

        Assert.Contains(
            "テストデータ", document.Content);
    }

    [Theory]
    [InlineData(MemoryDocumentFormat.Json)]
    [InlineData(MemoryDocumentFormat.Markdown)]
    public void Export_FiltersSensitiveMemory(
        MemoryDocumentFormat format)
    {
        var exporter =
            new MemoryDocumentExporter();

        var snapshot = CreateSnapshot(
            CreateEntry("PUBLIC_DATA"),

            CreateEntry(
                "INTERNAL_DATA",
                MemorySensitivity.Internal),

            CreateEntry(
                "CONFIDENTIAL_DATA",
                MemorySensitivity.Confidential));

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = snapshot,

                Format = format,

                AllowExport = true
            });

        Assert.Contains(
            "PUBLIC_DATA", document.Content);

        Assert.DoesNotContain(
            "INTERNAL_DATA", document.Content);

        Assert.DoesNotContain(
            "CONFIDENTIAL_DATA", document.Content);
    }

    [Fact]
    public void Export_AlwaysExcludesRestrictedMemory()
    {
        var exporter =
            new MemoryDocumentExporter();

        var snapshot = CreateSnapshot(
            CreateEntry(
                "RESTRICTED_DATA",
                MemorySensitivity.Restricted));

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = snapshot,

                AllowExport = true,

                MaximumSensitivity =
                    MemorySensitivity.Restricted
            });

        Assert.DoesNotContain(
            "RESTRICTED_DATA", document.Content);
    }

    [Theory]
    [InlineData(MemoryStatus.PendingReview)]
    [InlineData(MemoryStatus.Rejected)]
    [InlineData(MemoryStatus.Archived)]
    public void Export_ExcludesUnconfirmedMemory(
        MemoryStatus status)
    {
        var exporter =
            new MemoryDocumentExporter();

        var snapshot = CreateSnapshot(
            CreateEntry(
                "UNCONFIRMED_DATA",
                status: status));

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = snapshot,

                AllowExport = true
            });

        Assert.DoesNotContain(
            "UNCONFIRMED_DATA", document.Content);
    }

    [Theory]
    [InlineData(MemoryDocumentFormat.Json)]
    [InlineData(MemoryDocumentFormat.Markdown)]
    public void Import_RestoresContentSafely(
        MemoryDocumentFormat format)
    {
        var exporter =
            new MemoryDocumentExporter();

        var importer =
            new MemoryDocumentImporter();

        var original =
            CreateEntry("事実のみを記載する。");

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = CreateSnapshot(original),

                Format = format,

                AllowExport = true
            });

        var targetScope =
            new MemoryScope(
                "user002", "other-workspace");

        var imported = Assert.Single(
            importer.Import(
                document, targetScope));

        Assert.Equal(
            original.Content, imported.Content);

        Assert.NotEqual(
            original.Id, imported.Id);

        Assert.Equal(
            targetScope, imported.Scope);

        Assert.Equal(
            MemorySource.Imported, imported.Source);

        Assert.Equal(
            MemoryStatus.PendingReview,
            imported.Status);

        Assert.Equal(
            MemorySensitivity.Internal,
            imported.Sensitivity);

        Assert.Equal(1, imported.Revision);
    }

    [Fact]
    public void Import_RejectsInvalidMarkdown()
    {
        var importer =
            new MemoryDocumentImporter();

        var document = new MemoryDocument
        {
            Content = "# Invalid Memory",

            FileExtension = ".md",

            MediaType = "text/markdown",

            Format = MemoryDocumentFormat.Markdown
        };

        Assert.Throws<InvalidDataException>(
            () => importer.Import(
                document, _scope));
    }

    [Fact]
    public void Export_ExcludesCheckpointsByDefault()
    {
        var exporter =
            new MemoryDocumentExporter();

        var snapshot = CreateSnapshot() with
        {
            Checkpoints = new[]
            {
                new TaskCheckpoint
                {
                    Scope = _scope,

                    TaskId = "task001",

                    TaskName = "CHECKPOINT_DATA",

                    CurrentStage = "review",

                    NextAction = "確認する。",

                    Sensitivity =
                        MemorySensitivity.Public
                }
            }
        };

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = snapshot,

                AllowExport = true
            });

        Assert.DoesNotContain(
            "CHECKPOINT_DATA", document.Content);
    }

    [Fact]
    public void Export_IncludesAuthorizedCheckpoint()
    {
        var exporter =
            new MemoryDocumentExporter();

        var snapshot = CreateSnapshot() with
        {
            Checkpoints = new[]
            {
                new TaskCheckpoint
                {
                    Scope = _scope,

                    TaskId = "task001",

                    TaskName = "CHECKPOINT_DATA",

                    CurrentStage = "review",

                    NextAction = "確認する。",

                    Sensitivity =
                        MemorySensitivity.Public
                }
            }
        };

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = snapshot,

                AllowExport = true,

                IncludeCheckpoints = true
            });

        Assert.Contains(
            "CHECKPOINT_DATA", document.Content);
    }

    [Fact]
    public void Export_ExcludesCheckpointWithFilteredReference()
    {
        var exporter =
            new MemoryDocumentExporter();

        var entry = CreateEntry(
            "INTERNAL_DATA",
            MemorySensitivity.Internal);

        var snapshot = CreateSnapshot(entry)
            with
        {
            Checkpoints = new[]
                {
                    new TaskCheckpoint
                    {
                        Scope = _scope,

                        TaskId = "task001",

                        TaskName = "CHECKPOINT_DATA",

                        CurrentStage = "review",

                        NextAction = "確認する。",

                        Sensitivity =
                            MemorySensitivity.Public,

                        RelatedMemoryIds =
                            new[] { entry.Id }
                    }
                }
        };

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = snapshot,

                AllowExport = true,

                IncludeCheckpoints = true
            });

        Assert.DoesNotContain(
            "CHECKPOINT_DATA", document.Content);
    }

    [Fact]
    public void Export_RemovesSourceReference()
    {
        var exporter =
            new MemoryDocumentExporter();

        var entry = CreateEntry("テストデータ")
            with
        {
            SourceReference =
                    @"C:\Private\Company.xlsx"
        };

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = CreateSnapshot(entry),

                AllowExport = true
            });

        Assert.DoesNotContain(
            "Company.xlsx", document.Content);
    }

    [Fact]
    public void Markdown_RoundTripPreservesCodeFences()
    {
        var exporter =
            new MemoryDocumentExporter();

        var importer =
            new MemoryDocumentImporter();

        const string content =
            "説明\n```json\n{}\n```\n終了";

        var document = exporter.Export(
            new MemoryExportRequest
            {
                Snapshot = CreateSnapshot(
                    CreateEntry(content)),

                AllowExport = true
            });

        var imported = Assert.Single(
            importer.Import(document, _scope));

        Assert.Equal(content, imported.Content);
    }
}

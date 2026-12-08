using System.Text.RegularExpressions;
using OjtAssistant.Core.Interfaces;
using OjtAssistant.Core.Models.Memory;
using OjtAssistant.Core.Validation;

namespace OjtAssistant.Infrastructure.Storage.Memory;

/// <summary>
/// メモリ文書の取り込み
/// </summary>
public sealed class MemoryDocumentImporter
    : IMemoryDocumentImporter
{
    private const int MaximumDocumentLength =
        4_000_000;

    private readonly MemorySnapshotValidator _validator =
        new();

    public IReadOnlyList<MemoryEntry> Import(
        MemoryDocument document,
        MemoryScope targetScope)
    {
        ArgumentNullException.ThrowIfNull(document);

        ArgumentNullException.ThrowIfNull(targetScope);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            document.Content);

        if (document.Content.Length >
            MaximumDocumentLength)
        {
            throw new InvalidDataException(
                "メモリ文書のサイズが上限を超えています。");
        }

        var json = document.Format switch
        {
            MemoryDocumentFormat.Json =>
                document.Content,

            MemoryDocumentFormat.Markdown =>
                ExtractStructuredJson(document.Content),

            _ => throw new NotSupportedException(
                "対応していない取り込み形式です。")
        };

        var source = MemoryJsonSerializer
            .Deserialize<MemorySnapshot>(json);

        _validator.Validate(source);

        var now = DateTimeOffset.UtcNow;

        var imported = source.Entries
            .Where(entry =>
                entry.Status == MemoryStatus.Confirmed &&
                entry.Sensitivity !=
                    MemorySensitivity.Restricted)
            .Select(entry => entry with
            {
                Id = Guid.NewGuid(),

                Scope = targetScope,

                Source = MemorySource.Imported,

                Status = MemoryStatus.PendingReview,

                Sensitivity =
                    entry.Sensitivity <
                        MemorySensitivity.Internal
                    ? MemorySensitivity.Internal
                    : entry.Sensitivity,

                SourceReference = null,
                TemplateRegistrationId = null,
                TemplateMemory = null,

                Tags = entry.Tags.ToArray(),

                CreatedAt = now,

                UpdatedAt = now,

                Revision = 1
            })
            .ToArray();

        var validationSnapshot =
            MemorySnapshot.CreateEmpty(targetScope)
            with
            {
                Entries = imported
            };

        _validator.Validate(validationSnapshot);

        return Array.AsReadOnly(imported);
    }

    /// <summary>
    /// Markdownから構造化JSONを抽出する
    /// </summary>
    private static string ExtractStructuredJson(
        string markdown)
    {
        var normalized = markdown
            .Replace("\r\n", "\n")
            .TrimEnd();

        const string marker =
            "\n## Structured Memory\n";

        var index = normalized.LastIndexOf(
            marker,
            StringComparison.Ordinal);

        if (index < 0)
        {
            throw new InvalidDataException(
                "構造化メモリが存在しません。");
        }

        var section = normalized[
            (index + marker.Length)..].Trim();

        var match = Regex.Match(
            section,
            @"\A(?<fence>`{3,})json[ \t]*\n(?<json>[\s\S]*?)\n\k<fence>[ \t]*\z",
            RegexOptions.CultureInvariant,
            TimeSpan.FromSeconds(2));

        if (!match.Success)
        {
            throw new InvalidDataException(
                "構造化メモリの形式が正しくありません。");
        }

        return match.Groups["json"].Value;
    }
}

namespace OjtAssistant.Core.Models.Documents;

/// <summary>
/// スプレッドシート文書
/// </summary>
public sealed class SpreadsheetDocument
{
    public required string FileName { get; init; }

    public IReadOnlyList<DocumentSheet> Sheets { get; init; }
        = Array.Empty<DocumentSheet>();
}

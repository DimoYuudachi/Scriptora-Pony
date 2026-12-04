namespace OjtAssistant.Core.Models.Documents;

/// <summary>
/// セルの書式情報
/// </summary>
public sealed class CellStyle
{
    public bool IsBold { get; init; }

    public bool WrapText { get; init; }

    public bool HasBorder { get; init; }

    public string? BackgroundColor { get; init; }

    public string? FontColor { get; init; }

    public string? NumberFormat { get; init; }

    public string? HorizontalAlignment { get; init; }

    public string? VerticalAlignment { get; init; }
}

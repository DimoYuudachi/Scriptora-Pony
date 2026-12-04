using CommunityToolkit.Mvvm.ComponentModel;
using OjtAssistant.Core.Models.Documents;
using OjtAssistant.Core.Models.Writing;

namespace OjtAssistant.Desktop.ViewModels;

/// <summary>
/// 生成された入力項目の編集用モデル
/// </summary>
public sealed partial class EditableFieldViewModel
    : ObservableObject
{
    public bool IsHistoricalDraft { get; init; }

    public string Reason { get; init; } = "";
    public required string FieldId { get; init; }

    public required string Name { get; init; }

    public required CellPosition Position { get; init; }

    public string CellAddress =>
        $"R{Position.Row}C{Position.Column}";

    [ObservableProperty]
    private string value = string.Empty;

    [ObservableProperty]
    private bool isApproved = true;

    public ApprovedFieldValue ToApprovedField()
    {
        return new ApprovedFieldValue
        {
            FieldId = FieldId,
            Position = Position,
            Value = Value
        };
    }
}


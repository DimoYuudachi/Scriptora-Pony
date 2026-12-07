using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Validation;

public static class TemplateFieldConstraints
{
    public static string? GetError(
        TemplateField field)
    {
        if (field.MinValue is double min &&
            !double.IsFinite(min))
        {
            return "最小値が正しくありません。";
        }

        if (field.MaxValue is double max &&
            !double.IsFinite(max))
        {
            return "最大値が正しくありません。";
        }

        if (field.MinValue.HasValue &&
            field.MaxValue.HasValue &&
            field.MinValue.Value > field.MaxValue.Value)
        {
            return "最小値と最大値の指定が正しくありません。";
        }

        bool isNumeric =
            field.DataType is
                FieldDataType.Number or
                FieldDataType.Percentage;

        if (!isNumeric &&
            (field.MinValue.HasValue ||
             field.MaxValue.HasValue))
        {
            return "数値型以外に数値制限が設定されています。";
        }

        if (field.MaxLength.HasValue &&
            (field.MaxLength.Value <= 0 ||
             field.DataType != FieldDataType.Text))
        {
            return "文字数制限の指定が正しくありません。";
        }

        return null;
    }
}

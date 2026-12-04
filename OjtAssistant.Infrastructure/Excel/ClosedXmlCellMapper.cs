using System.Globalization;
using ClosedXML.Excel;
using OjtAssistant.Core.Models.Documents;

namespace OjtAssistant.Infrastructure.Excel;

/// <summary>
/// ClosedXMLのセル情報をドメインモデルに変換する
/// </summary>
internal static class ClosedXmlCellMapper
{
    public static DocumentCell Map(IXLCell cell)
    {
        // 数式セルは再計算せず、保存済みの値を使用する
        var value = cell.HasFormula
            ? cell.CachedValue
            : cell.Value;

        return new DocumentCell
        {
            Position = new CellPosition(
                cell.Address.RowNumber,
                cell.Address.ColumnNumber),

            DataType = MapDataType(value.Type),

            RawValue = value.ToString(
                CultureInfo.InvariantCulture),

            DisplayText = cell.HasFormula
                ? value.ToString(CultureInfo.InvariantCulture)
                : cell.GetFormattedString(),

            Formula = cell.HasFormula
                ? cell.FormulaA1
                : null,

            Style = MapStyle(cell.Style)
        };
    }

    /// <summary>
    /// データ型を変換する
    /// </summary>
    private static CellDataType MapDataType(
        XLDataType dataType)
    {
        return dataType switch
        {
            XLDataType.Blank => CellDataType.Empty,
            XLDataType.Text => CellDataType.Text,
            XLDataType.Number => CellDataType.Number,
            XLDataType.Boolean => CellDataType.Boolean,
            XLDataType.DateTime => CellDataType.DateTime,
            XLDataType.TimeSpan => CellDataType.TimeSpan,
            XLDataType.Error => CellDataType.Error,
            _ => CellDataType.Unknown
        };
    }

    /// <summary>
    /// セルの書式情報を取得する
    /// </summary>
    private static CellStyle MapStyle(IXLStyle style)
    {
        return new CellStyle
        {
            IsBold = style.Font.Bold,

            WrapText = style.Alignment.WrapText,

            HasBorder =
                style.Border.TopBorder != XLBorderStyleValues.None ||
                style.Border.BottomBorder != XLBorderStyleValues.None ||
                style.Border.LeftBorder != XLBorderStyleValues.None ||
                style.Border.RightBorder != XLBorderStyleValues.None,

            BackgroundColor =
                style.Fill.PatternType == XLFillPatternValues.None
                    ? null
                    : MapColor(style.Fill.BackgroundColor),

            FontColor = MapColor(style.Font.FontColor),

            NumberFormat = style.NumberFormat.Format,

            HorizontalAlignment =
                style.Alignment.Horizontal.ToString(),

            VerticalAlignment =
                style.Alignment.Vertical.ToString()
        };
    }

    /// <summary>
    /// 色情報を文字列に変換する
    /// </summary>
    private static string? MapColor(XLColor color)
    {
        if (!color.HasValue)
        {
            return null;
        }

        if (color.ColorType == XLColorType.Color)
        {
            var rgb = color.Color;

            return $"#{rgb.R:X2}{rgb.G:X2}{rgb.B:X2}";
        }

        // テーマ色・インデックス色を保持する
        return color.ToString();
    }
}

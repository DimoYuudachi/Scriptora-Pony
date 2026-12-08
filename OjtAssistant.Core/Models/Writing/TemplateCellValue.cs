using System.Globalization;
using OjtAssistant.Core.Models.Templates;

namespace OjtAssistant.Core.Models.Writing;

public static class TemplateCellValue
{
    public static string Normalize(string value, TemplateField field, CultureInfo culture)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string input = value.Trim();
        switch (field.DataType)
        {
            case FieldDataType.Text:
                if (input.Length > (field.MaxLength ?? 32767) || input.Length > 32767)
                    throw new InvalidDataException("Text exceeds the field length limit.");
                return input;
            case FieldDataType.Number:
            case FieldDataType.Percentage:
                bool percent = field.DataType == FieldDataType.Percentage && input.EndsWith(culture.NumberFormat.PercentSymbol,
                    StringComparison.Ordinal);
                if (percent)
                    input = input[..^culture.NumberFormat.PercentSymbol.Length].TrimEnd();
                const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
                if (!decimal.TryParse(input, style, culture, out decimal number))
                    throw new InvalidDataException("The value is not an unambiguous number in the selected input culture.");

                // Excel stores 15 significant digits. Refuse silently rounded input.
                string digits = string.Concat(input.Where(char.IsAsciiDigit)).TrimStart('0').TrimEnd('0');
                const string decimalFormat = "0.############################";
                if (digits.Length > 15 || CanonicalInput(input, culture.NumberFormat) !=
                    number.ToString(decimalFormat, CultureInfo.InvariantCulture))
                    throw new InvalidDataException("The value exceeds Excel numeric precision.");
                if (percent)
                {
                    decimal scaled = number / 100m;
                    if (scaled * 100m != number)
                        throw new InvalidDataException("The percentage exceeds numeric precision.");
                    number = scaled;
                }
                if ((digits.Length > 0 && number == 0) || (field.MinValue is double min && (double)number < min) ||
                    (field.MaxValue is double max && (double)number > max))
                    throw new InvalidDataException("The value exceeds the field bounds or numeric precision.");
                return number.ToString(decimalFormat, CultureInfo.InvariantCulture);
            case FieldDataType.Date:
                bool isDate = DateOnly.TryParseExact(input, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) ||
                    DateOnly.TryParseExact(input, culture.DateTimeFormat.ShortDatePattern, culture,
                        DateTimeStyles.None, out date);
                if (isDate && date >= new DateOnly(1900, 1, 1))
                    return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                throw new InvalidDataException("Use an ISO date or the selected culture's short date.");
            case FieldDataType.Boolean:
                return bool.TryParse(input, out bool flag) ? flag ? "true" : "false"
                    : throw new InvalidDataException("A Boolean field requires true or false.");
            default:
                throw new InvalidDataException("Unsupported template field type.");
        }
    }

    public static object ToNative(string value, FieldDataType? type) => type switch
    {
        null or FieldDataType.Text => value,
        FieldDataType.Number or FieldDataType.Percentage =>
            double.Parse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture),
        FieldDataType.Date => DateTime.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
        FieldDataType.Boolean => bool.Parse(value),
        _ => throw new InvalidDataException("Unsupported template field type.")
    };

    private static string CanonicalInput(string input, NumberFormatInfo format)
    {
        bool negative = input.StartsWith(format.NegativeSign, StringComparison.Ordinal);
        if (negative)
            input = input[format.NegativeSign.Length..];
        else if (input.StartsWith(format.PositiveSign, StringComparison.Ordinal))
            input = input[format.PositiveSign.Length..];
        var parts = input.Split(format.NumberDecimalSeparator);
        string whole = parts[0].TrimStart('0');
        if (whole.Length == 0)
            whole = "0";
        string fraction = parts.Length == 2 ? parts[1].TrimEnd('0') : "";
        return (negative && (whole != "0" || fraction.Length != 0) ? "-" : "") +
            whole + (fraction.Length == 0 ? "" : "." + fraction);
    }
}

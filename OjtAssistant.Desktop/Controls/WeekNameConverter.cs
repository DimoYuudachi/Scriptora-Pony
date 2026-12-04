using System.Globalization;
using OjtAssistant.Desktop.Resources;
using System.Windows.Data;

namespace OjtAssistant.Desktop.Controls;

public sealed class WeekNameConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is string name && DateTime.TryParseExact(name, "'OJT_'yyMMdd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? UiText.Format("Week.Formatted", date) : value;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

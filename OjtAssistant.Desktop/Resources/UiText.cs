using System.Globalization;

namespace OjtAssistant.Desktop.Resources;

internal static class UiText
{
    public static string Get(string key) => System.Windows.Application.Current.TryFindResource(key) as string
        ?? throw new InvalidOperationException($"Missing UI string resource: {key}");
    public static string Format(string key, params object?[] values) => string.Format(CultureInfo.CurrentCulture, Get(key), values);
}

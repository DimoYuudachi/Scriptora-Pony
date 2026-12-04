using System.Reflection;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OjtAssistant.Desktop.Configuration;

public static class AppBrand
{
    private static readonly Assembly Metadata = typeof(AppBrand).Assembly;

    public static string ProductName { get; } = Metadata.GetCustomAttribute<AssemblyProductAttribute>()!.Product;
    public static string Version { get; } = Metadata.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    public static string Description { get; } = Metadata.GetCustomAttribute<AssemblyDescriptionAttribute>()!.Description;
    public static string Developer { get; } = Metadata.GetCustomAttribute<AssemblyCompanyAttribute>()!.Company;
    public static string Copyright { get; } = Metadata.GetCustomAttribute<AssemblyCopyrightAttribute>()!.Copyright;
    public static string GitHubUrl { get; } = Metadata.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(attribute => attribute.Key == "GitHubUrl").Value!;
    public static Uri GitHubUri { get; } = new(GitHubUrl, UriKind.Absolute);
    public static ImageSource Icon { get; } = BitmapFrame.Create(
        new Uri("pack://application:,,,/OjtAssistant.Desktop;component/Assets/AppIcon.ico"));
    public static ImageSource AboutIcon { get; } = new BitmapImage(
        new Uri("pack://application:,,,/OjtAssistant.Desktop;component/Assets/AppIcon.png"));
}

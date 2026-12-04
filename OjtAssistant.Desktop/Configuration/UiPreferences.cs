using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using OjtAssistant.Desktop.Resources;

namespace OjtAssistant.Desktop.Configuration;

public sealed class UiPreferences : INotifyPropertyChanged
{
    private readonly string path;
    private bool? enabled;
    public event PropertyChangedEventHandler? PropertyChanged;

    public UiPreferences() : this(Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "OjtAssistant", "appearance.json")) { }

    internal UiPreferences(string path)
    {
        this.path = path;
        try
        {
            if (File.Exists(path))
                enabled = JsonSerializer.Deserialize<Appearance>(File.ReadAllText(path))?.ShowWaitingAnimation;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            LoadError = UiText.Get("Settings.DisplayRestoreFailed");
        }
    }

    public string? LoadError { get; }
    public bool ShowWaitingAnimation => enabled ?? true;

    public void SetWaitingAnimation(bool value)
    {
        if (enabled == value) return;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Appearance(value)));
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
        enabled = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowWaitingAnimation)));
    }

    private sealed record Appearance(bool? ShowWaitingAnimation);
}


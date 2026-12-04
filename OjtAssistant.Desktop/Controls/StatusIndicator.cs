using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OjtAssistant.Desktop.Controls;

public enum StatusState { Neutral, Success, Warning, Error, Busy }

public sealed class StatusIndicator : UserControl
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(StatusIndicator), new PropertyMetadata("", Changed));
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(StatusState), typeof(StatusIndicator), new PropertyMetadata(StatusState.Neutral, Changed));
    public static readonly DependencyProperty IsBusyProperty = DependencyProperty.Register(
        nameof(IsBusy), typeof(bool), typeof(StatusIndicator), new PropertyMetadata(false, Changed));

    private readonly Ellipse light = new() { Width = 9, Height = 9, Margin = new Thickness(0, 5, 8, 0),
        VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock label = new() { TextWrapping = TextWrapping.Wrap };

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public StatusState State { get => (StatusState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public bool IsBusy { get => (bool)GetValue(IsBusyProperty); set => SetValue(IsBusyProperty, value); }

    public StatusIndicator()
    {
        var panel = new DockPanel();
        DockPanel.SetDock(light, Dock.Left);
        panel.Children.Add(light);
        panel.Children.Add(label);
        Content = panel;
        Update();
    }

    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((StatusIndicator)sender).Update();

    private void Update()
    {
        label.Text = Text;
        var visible = string.IsNullOrWhiteSpace(Text) ? Visibility.Collapsed : Visibility.Visible;
        light.Visibility = visible;
        label.Visibility = visible;
        var state = IsBusy ? StatusState.Busy : State;
        var color = state switch { StatusState.Success => "Green", StatusState.Error => "Red",
            StatusState.Busy => "Cyan", StatusState.Warning => "Yellow", _ => "DisabledText" };
        light.Fill = (Brush)FindResource($"Brush.{color}");
        light.Stroke = (Brush)FindResource("Brush.Ink");
        light.StrokeThickness = 1;
    }
}




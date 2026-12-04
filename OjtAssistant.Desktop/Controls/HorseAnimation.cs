using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using OjtAssistant.Desktop.ViewModels;

namespace OjtAssistant.Desktop.Controls;

/// <summary>Composition clocks animate the centered sprite. Its position never indicates progress.</summary>
public sealed class HorseAnimation : Grid
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(nameof(State),
        typeof(GenerationState), typeof(HorseAnimation), new PropertyMetadata(GenerationState.Idle, Changed));
    public static readonly DependencyProperty AnimateProperty = DependencyProperty.Register(nameof(Animate),
        typeof(bool), typeof(HorseAnimation), new PropertyMetadata(true, Changed));
    private static readonly IReadOnlyDictionary<string, BitmapSource> Frames = LoadFrames();
    private readonly Image horse = new() { HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 22), Stretch = Stretch.Fill };
    private readonly TranslateTransform groundMotion = new();
    private readonly Canvas stars = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    public GenerationState State { get => (GenerationState)GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public bool Animate { get => (bool)GetValue(AnimateProperty); set => SetValue(AnimateProperty, value); }

    public HorseAnimation()
    {
        Height = 150;
        IsHitTestVisible = false;
        ClipToBounds = true;
        UseLayoutRounding = SnapsToDevicePixels = true;
        RenderOptions.SetBitmapScalingMode(horse, BitmapScalingMode.NearestNeighbor);
        var scenery = new Canvas();
        Pixel(scenery, "Yellow", 318, 12, 24, 24);
        Pixel(scenery, "Paper", 24, 28, 50, 8); Pixel(scenery, "Paper", 36, 20, 26, 8);
        Pixel(scenery, "Paper", 252, 52, 54, 8); Pixel(scenery, "Paper", 268, 44, 24, 8);
        Children.Add(scenery);
        Children.Add(new Border { Height = 22, VerticalAlignment = VerticalAlignment.Bottom, Background = Brush("Dirt") });
        Children.Add(new Border { Height = 4, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 18), Background = Brush("Green") });
        var marks = new Canvas { Height = 18, VerticalAlignment = VerticalAlignment.Bottom, RenderTransform = groundMotion };
        for (var x = 0; x < 960; x += 40) Pixel(marks, "Ink", x, 8, 6, 3);
        Children.Add(marks); Children.Add(horse);
        for (var i = 0; i < 4; i++)
        {
            Pixel(stars, i % 2 == 0 ? "Pink" : "Yellow", 120 + 44 * i, 24 + 12 * (i % 2), 6, 18);
            Pixel(stars, i % 2 == 0 ? "Pink" : "Yellow", 114 + 44 * i, 30 + 12 * (i % 2), 18, 6);
        }
        Children.Add(stars);
        Loaded += (_, _) => UpdateAnimation(); SizeChanged += (_, _) => UpdateScale();
        IsVisibleChanged += (_, _) => { if (IsVisible) UpdateAnimation(); };
        Unloaded += (_, _) => { horse.BeginAnimation(Image.SourceProperty, null); groundMotion.BeginAnimation(TranslateTransform.XProperty, null); };
    }
    private static Brush Brush(string name) => (Brush)System.Windows.Application.Current.FindResource($"Brush.{name}");
    private static void Pixel(Canvas canvas, string color, double x, double y, double width, double height)
    {
        var pixel = new Rectangle { Width = width, Height = height, Fill = Brush(color) };
        Canvas.SetLeft(pixel, x); Canvas.SetTop(pixel, y); canvas.Children.Add(pixel);
    }
    private static IReadOnlyDictionary<string, BitmapSource> LoadFrames()
    {
        var frames = new[] { "stand", "run1", "run2", "eat", "jump", "down", "jump0", "jump1", "jump2", "jump3" }
            .ToDictionary(name => name, name => {
                var bitmap = new BitmapImage(new Uri($"pack://application:,,,/OjtAssistant.Desktop;component/Assets/horse_{name}.png"));
                bitmap.Freeze(); return (BitmapSource)bitmap;
            });
        var sheet = new BitmapImage(new Uri("pack://application:,,,/OjtAssistant.Desktop;component/Assets/Horse.png"));
        var eating = new CroppedBitmap(sheet, new Int32Rect(26, 3 * 17, 26, 17));
        eating.Freeze();
        frames["eat2"] = eating;
        return frames;
    }
    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) => ((HorseAnimation)sender).UpdateAnimation();
    private void UpdateScale()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var scale = Math.Max(1, Math.Floor(Math.Min(6 * dpi.DpiScaleY, (ActualHeight - 24) / 17 * dpi.DpiScaleY)));
        horse.Width = 26 * scale / dpi.DpiScaleX; horse.Height = 17 * scale / dpi.DpiScaleY;
    }
    private void UpdateAnimation()
    {
        if (!IsLoaded) return;
        UpdateScale();
        Background = State == GenerationState.Failed ? Brush("DisabledFill") : Brush("Sky");
        stars.Visibility = Animate && State == GenerationState.Succeeded ? Visibility.Visible : Visibility.Collapsed;
        horse.BeginAnimation(Image.SourceProperty, null); groundMotion.BeginAnimation(TranslateTransform.XProperty, null);
        var frame = State switch {
            GenerationState.LongWait => "eat", GenerationState.Failed or GenerationState.PartiallySucceeded => "down",
            GenerationState.Succeeded => "jump", _ => "stand"
        };
        horse.Source = Frames[frame];
        if (!Animate) return;
        string[]? sequence = State switch {
            GenerationState.Loading or GenerationState.Running => ["run1", "run2"],
            GenerationState.LongWait => ["eat", "eat2"],
            GenerationState.Succeeded => ["jump0", "jump1", "jump2", "jump3"], _ => null
        };
        if (sequence is null) return;
        var animation = new ObjectAnimationUsingKeyFrames {
            Duration = TimeSpan.FromMilliseconds(sequence.Length * 150),
            RepeatBehavior = State == GenerationState.Succeeded ? new RepeatBehavior(1) : RepeatBehavior.Forever,
            FillBehavior = FillBehavior.HoldEnd
        };
        for (var i = 0; i < sequence.Length; i++) animation.KeyFrames.Add(new DiscreteObjectKeyFrame(Frames[sequence[i]], KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(i * 150))));
        horse.BeginAnimation(Image.SourceProperty, animation);
        if (State is GenerationState.Loading or GenerationState.Running)
            groundMotion.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -40,
                TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
    }
}

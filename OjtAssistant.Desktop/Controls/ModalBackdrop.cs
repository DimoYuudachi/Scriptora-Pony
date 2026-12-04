using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace OjtAssistant.Desktop.Controls;

/// <summary>An owned transparent window dims the entire owner, including its non-client title bar.</summary>
internal sealed class ModalBackdrop : IDisposable
{
    private readonly Window owner;
    private readonly Window shade;
    private bool disposed;

    public ModalBackdrop(Window owner)
    {
        this.owner = owner;
        shade = new Window
        {
            Owner = owner, WindowStyle = WindowStyle.None, AllowsTransparency = true,
            Background = new SolidColorBrush(Color.FromArgb(115, 27, 27, 58)),
            ShowInTaskbar = false, ShowActivated = false, Focusable = false,
            ResizeMode = ResizeMode.NoResize, Width = 1, Height = 1
        };
        shade.SourceInitialized += (_, _) => Position();
        owner.LocationChanged += Reposition;
        owner.SizeChanged += Reposition;
        shade.Show();
        Position();
    }

    private void Reposition(object? sender, EventArgs args) => Position();
    private void Position()
    {
        var handle = new WindowInteropHelper(owner).Handle;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect)) return;
        SetWindowPos(new WindowInteropHelper(shade).Handle, IntPtr.Zero, rect.Left, rect.Top,
            rect.Right - rect.Left, rect.Bottom - rect.Top, 0x0010 | 0x0004);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        owner.LocationChanged -= Reposition;
        owner.SizeChanged -= Reposition;
        shade.Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr handle, IntPtr after, int x, int y, int width, int height, uint flags);
}

using System.Windows;
using System.Windows.Interop;
using Pulse.Interop;
using Pulse.ViewModels;

namespace Pulse;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        _vm = vm;
        InitializeComponent();
        DataContext = vm;
        Topmost = vm.Settings.AlwaysOnTop;
        var s = vm.Settings;
        Width = Math.Max(MinWidth, s.WindowWidth);
        Height = Math.Max(MinHeight, s.WindowHeight);
        if (!double.IsNaN(s.WindowLeft) && !double.IsNaN(s.WindowTop) && IsOnScreen(s.WindowLeft, s.WindowTop))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = s.WindowLeft;
            Top = s.WindowTop;
        }
        if (s.WindowMaximized) WindowState = WindowState.Maximized;
        StateChanged += (_, _) => _vm.WindowVisible = WindowState != WindowState.Minimized && IsVisible;
    }

    static bool IsOnScreen(double left, double top) =>
        left >= SystemParameters.VirtualScreenLeft - 50 && top >= SystemParameters.VirtualScreenTop - 50 &&
        left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 100 &&
        top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 100;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        var dark = 1;
        Native.DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));          // DWMWA_USE_IMMERSIVE_DARK_MODE
        var caption = 0x001D1714;                                                  // #14171D as COLORREF (0x00BBGGRR)
        Native.DwmSetWindowAttribute(hwnd, 35, ref caption, sizeof(int));        // DWMWA_CAPTION_COLOR (Win11)
        var border = 0x00372C26;
        Native.DwmSetWindowAttribute(hwnd, 34, ref border, sizeof(int));         // DWMWA_BORDER_COLOR
    }

    public void SaveBounds()
    {
        var s = _vm.Settings;
        var b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (b.IsEmpty) return;
        s.WindowLeft = b.Left;
        s.WindowTop = b.Top;
        s.WindowWidth = b.Width;
        s.WindowHeight = b.Height;
        s.WindowMaximized = WindowState == WindowState.Maximized;
    }
}

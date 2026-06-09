using System.Windows;
using System.Runtime.InteropServices;

namespace OverlayApp;

public partial class App : System.Windows.Application
{
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        DpiAwareness.EnablePerMonitorV2();
        base.OnStartup(e);
        _window = new MainWindow();
    }
}

internal static class DpiAwareness
{
    private static readonly nint PerMonitorAwareV2 = new(-4);

    public static void EnablePerMonitorV2()
    {
        try
        {
            SetProcessDpiAwarenessContext(PerMonitorAwareV2);
        }
        catch
        {
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessDpiAwarenessContext(nint dpiAwarenessContext);
}

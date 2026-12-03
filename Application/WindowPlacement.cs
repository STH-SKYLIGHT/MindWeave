using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MindWeave;

// Win32 monitor bounds are physical pixels, including on secondary monitors with different DPI.
internal sealed class WindowPlacement : IDisposable
{
    private readonly Window window;
    private readonly Func<string> mode;
    private HwndSource? source;
    private bool pending;
    public WindowPlacement(Window window, Func<string> mode)
    {
        this.window = window; this.mode = mode;
        window.SourceInitialized += OnSourceInitialized;
        window.Loaded += OnLoaded;
    }
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle);
        source?.AddHook(WindowMessage);
        Refresh();
    }
    private void OnLoaded(object sender, RoutedEventArgs e) => Refresh();
    public void Refresh()
    {
        if (pending || source is null) return;
        pending = true;
        window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            pending = false;
            if (source is null || window.WindowState != WindowState.Maximized || mode() == "windowed") return;
            var bounds = GetMonitorBounds(source.Handle, mode() == "fullscreen");
            if (bounds is not { } rect || !GetWindowRect(source.Handle, out var actual) || actual.Equals(rect)) return;
            SetWindowPos(source.Handle, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, 0x0014);
        }));
    }
    private IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0024 && mode() != "windowed") // WM_GETMINMAXINFO
        {
            var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor))
            {
                var bounds = mode() == "fullscreen" ? monitor.Monitor : monitor.Work;
                var limits = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                limits.MaxPosition = new NativePoint(bounds.Left - monitor.Monitor.Left, bounds.Top - monitor.Monitor.Top);
                limits.MaxSize = new NativePoint(bounds.Width, bounds.Height);
                limits.MaxTrackSize = limits.MaxSize;
                Marshal.StructureToPtr(limits, lParam, false); handled = true;
            }
        }
        else if (message is 0x02e0 or 0x007e or 0x001a) Refresh(); // DPI, display, work area changes
        return IntPtr.Zero;
    }
    internal static NativeRect? GetMonitorBounds(IntPtr hwnd, bool full)
    {
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        return GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref monitor) ? full ? monitor.Monitor : monitor.Work : null;
    }
    public void Dispose()
    {
        window.SourceInitialized -= OnSourceInitialized; window.Loaded -= OnLoaded;
        source?.RemoveHook(WindowMessage); source = null;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct NativeRect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint(int x, int y) { public int X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential)] private struct MinMaxInfo { public NativePoint Reserved, MaxSize, MaxPosition, MinTrackSize, MaxTrackSize; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
}

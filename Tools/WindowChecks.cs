using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using MindWeave;

internal static class WindowChecks
{
    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        try
        {
            window.ApplyTemplate();
            new WindowInteropHelper(window).EnsureHandle(); Flush(); Check("initial borderless", false);
            window.WindowState = WindowState.Normal; Flush();
            window.WindowState = WindowState.Maximized; Flush(); Check("maximize after restore", false);
            SetMode("fullscreen"); Check("fullscreen", true);
            SetMode("windowed");
            if (window.WindowStyle != WindowStyle.SingleBorderWindow || window.WindowState != WindowState.Normal) throw new InvalidOperationException("Windowed state mismatch");
            SetMode("borderless"); Check("return to borderless", false);
        }
        finally { window.Close(); Application.Current.Shutdown(); }

        void SetMode(string mode)
        {
            typeof(MainWindow).GetMethod("ApplyWindowMode", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [mode]); Flush();
        }
        void Check(string label, bool full)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info) || !GetWindowRect(hwnd, out var actual) || !GetClientRect(hwnd, out var client)) throw new InvalidOperationException("Cannot query window bounds");
            var expected = full ? info.Monitor : info.Work;
            var origin = new PointI(); ClientToScreen(hwnd, ref origin);
            if (!actual.Equals(expected) || client.Right != expected.Right - expected.Left || client.Bottom != expected.Bottom - expected.Top || origin.X != expected.Left || origin.Y != expected.Top)
                throw new InvalidOperationException($"{label}: expected {expected}; window {actual}; client {origin.X},{origin.Y} {client}");
            Console.WriteLine($"PASS {label}: window and content fill {expected}");
        }
    }
    private static void Flush()
    {
        for (var i = 0; i < 3; i++)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }
    [StructLayout(LayoutKind.Sequential)] private struct RectI
    {
        public int Left, Top, Right, Bottom;
        public override readonly string ToString() => $"({Left},{Top})-({Right},{Bottom})";
    }
    [StructLayout(LayoutKind.Sequential)] private struct PointI { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public RectI Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetWindowRect(IntPtr hwnd, out RectI rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetClientRect(IntPtr hwnd, out RectI rect);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ClientToScreen(IntPtr hwnd, ref PointI point);
}

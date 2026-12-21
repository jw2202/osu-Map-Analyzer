using System;
using System.Diagnostics;

namespace OsuMapAnalyzer.Overlay;

/// <summary>Where the game's window is on the desktop, in physical pixels.</summary>
/// <param name="IsTopmost">The window keeps itself above all ordinary windows.</param>
/// <param name="FillsMonitor">The window covers its monitor exactly, edge to edge.</param>
internal readonly record struct WindowPlacement(
    int ClientX,
    int ClientY,
    int ClientWidth,
    int ClientHeight,
    bool IsForeground,
    bool IsMinimized,
    bool IsTopmost,
    bool FillsMonitor);

/// <summary>Tracks the game's top-level window. Only queries it; never moves, focuses or changes it.</summary>
internal sealed class GameWindow
{
    private readonly int processId;
    private IntPtr handle;

    public GameWindow(int processId)
    {
        this.processId = processId;
    }

    public WindowPlacement? Query()
    {
        if (handle == IntPtr.Zero || !Native.IsWindow(handle))
        {
            try
            {
                using Process process = Process.GetProcessById(processId);
                handle = process.MainWindowHandle;
            }
            catch (Exception e) when (e is ArgumentException || e is InvalidOperationException)
            {
                // The process is gone.
                handle = IntPtr.Zero;
            }

            if (handle == IntPtr.Zero)
                return null;
        }

        if (!Native.GetClientRect(handle, out Native.Rect client))
            return null;

        var origin = new Native.Point();
        Native.ClientToScreen(handle, ref origin);

        bool topmost = (Native.GetWindowLongPtr(handle, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOPMOST) != 0;

        return new WindowPlacement(
            origin.X,
            origin.Y,
            client.Right - client.Left,
            client.Bottom - client.Top,
            Native.GetForegroundWindow() == handle,
            Native.IsIconic(handle),
            topmost,
            fillsMonitor());
    }

    private bool fillsMonitor()
    {
        var info = new Native.MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.MonitorInfo>() };

        if (!Native.GetWindowRect(handle, out Native.Rect window)
            || !Native.GetMonitorInfo(Native.MonitorFromWindow(handle, Native.MONITOR_DEFAULTTONEAREST), ref info))
            return false;

        return window.Left == info.Monitor.Left && window.Top == info.Monitor.Top
               && window.Right == info.Monitor.Right && window.Bottom == info.Monitor.Bottom;
    }
}

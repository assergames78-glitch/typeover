using static TypeOver.NativeMethods;

namespace TypeOver;

// Works out where the laptop cursor may go while capturing. The taskbar is
// always on top of other windows, so if the clip overlapped it a click would
// land on the taskbar, switch focus away and end capture. An auto-hide
// taskbar, Snap layouts and other edge features open when the cursor touches
// the screen edge. So the clip is the window's client area (no title bar
// buttons), trimmed to the monitor's work area (no taskbar) and kept a few
// pixels away from the monitor edges.
static class CursorClip
{
    public const int EdgeMargin = 4;
    const int MinimumSize = 40;

    public static RECT Compute(RECT client, RECT monitor, RECT workArea, int margin = EdgeMargin)
    {
        var safeArea = Intersect(workArea, Inset(monitor, margin));
        var clip = Intersect(client, safeArea);
        if (Width(clip) >= MinimumSize && Height(clip) >= MinimumSize)
            return clip;

        // The window is almost entirely off screen or behind the taskbar.
        // Keep the cursor somewhere safe in the middle of the work area.
        var centerX = (safeArea.Left + safeArea.Right) / 2;
        var centerY = (safeArea.Top + safeArea.Bottom) / 2;
        return new RECT
        {
            Left = centerX - MinimumSize,
            Top = centerY - MinimumSize,
            Right = centerX + MinimumSize,
            Bottom = centerY + MinimumSize
        };
    }

    // Returns null if the window's geometry can't be read.
    public static RECT? ForWindow(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out var client))
            return null;
        var origin = new POINT();
        if (!ClientToScreen(hwnd, ref origin))
            return null;
        client.Left += origin.X;
        client.Right += origin.X;
        client.Top += origin.Y;
        client.Bottom += origin.Y;

        var info = new MONITORINFO { Size = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            return null;

        return Compute(client, info.Monitor, info.WorkArea);
    }

    static RECT Inset(RECT r, int margin) => new()
    {
        Left = r.Left + margin,
        Top = r.Top + margin,
        Right = r.Right - margin,
        Bottom = r.Bottom - margin
    };

    static RECT Intersect(RECT a, RECT b) => new()
    {
        Left = Math.Max(a.Left, b.Left),
        Top = Math.Max(a.Top, b.Top),
        Right = Math.Min(a.Right, b.Right),
        Bottom = Math.Min(a.Bottom, b.Bottom)
    };

    static int Width(RECT r) => r.Right - r.Left;
    static int Height(RECT r) => r.Bottom - r.Top;
}

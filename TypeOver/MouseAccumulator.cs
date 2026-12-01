namespace TypeOver;

[Flags]
enum MouseButtons : byte
{
    None = 0,
    Left = 1,
    Right = 2,
    Middle = 4
}

// Collects pointer, wheel and pan deltas between flushes and turns them into
// 7-byte mouse reports. Values that don't fit a report's field range are
// clamped and the remainder is carried into the next report. Not thread-safe;
// MouseSender serialises access.
sealed class MouseAccumulator
{
    public const int MaxMotion = short.MaxValue;   // logical range is -32767..32767
    public const int MaxScroll = sbyte.MaxValue;   // logical range is -127..127
    public const double WheelDelta = 120;          // Windows units per wheel notch

    double _x, _y, _wheel, _pan;
    MouseButtons _buttons, _sentButtons;
    bool _missedTick;

    public double PointerSpeed { get; set; } = 1;
    public double ScrollSpeed { get; set; } = 1;
    public bool InvertScroll { get; set; }

    public MouseButtons Buttons => _buttons;

    public bool HasMotion =>
        (int)_x != 0 || (int)_y != 0 || (int)_wheel != 0 || (int)_pan != 0;

    public bool HasPending => HasMotion || _buttons != _sentButtons;

    public void AddMotion(int dx, int dy)
    {
        _x += dx * PointerSpeed;
        _y += dy * PointerSpeed;
    }

    // delta is a WM_MOUSEWHEEL value: positive scrolls the view up.
    public void AddWheel(int delta) => _wheel += ScrollAmount(delta);

    // delta is a WM_MOUSEHWHEEL value: positive scrolls the view right.
    public void AddPan(int delta) => _pan += ScrollAmount(delta);

    // Returns true if the button state changed.
    public bool SetButton(MouseButtons button, bool down)
    {
        var buttons = down ? _buttons | button : _buttons & ~button;
        if (buttons == _buttons)
            return false;
        _buttons = buttons;
        return true;
    }

    // Builds a report from what has accumulated, or returns null if there is
    // nothing new to send.
    public byte[]? TakeReport()
    {
        _missedTick = false;
        if (!HasPending)
            return null;

        var x = Take(ref _x, MaxMotion);
        var y = Take(ref _y, MaxMotion);
        var wheel = Take(ref _wheel, MaxScroll);
        var pan = Take(ref _pan, MaxScroll);
        _sentButtons = _buttons;
        return Build(_buttons, x, y, wheel, pan);
    }

    // Called when a flush tick couldn't send because the link was busy. Motion
    // that already waited through one full flush interval is dropped rather
    // than delivered late, so the pointer never replays stale movement.
    public void TickBlocked()
    {
        if (!HasMotion)
            return;
        if (_missedTick)
            DiscardMotion();
        else
            _missedTick = true;
    }

    public void DiscardMotion()
    {
        _x = _y = _wheel = _pan = 0;
        _missedTick = false;
    }

    // Forgets everything, including held buttons. The caller sends an all-zero report.
    public void Reset()
    {
        DiscardMotion();
        _buttons = _sentButtons = MouseButtons.None;
    }

    public static byte[] Build(MouseButtons buttons, int x, int y, int wheel, int pan)
    {
        x = Math.Clamp(x, -MaxMotion, MaxMotion);
        y = Math.Clamp(y, -MaxMotion, MaxMotion);
        wheel = Math.Clamp(wheel, -MaxScroll, MaxScroll);
        pan = Math.Clamp(pan, -MaxScroll, MaxScroll);
        return
        [
            (byte)((byte)buttons & 0x07),
            (byte)x, (byte)(x >> 8),
            (byte)y, (byte)(y >> 8),
            (byte)(sbyte)wheel,
            (byte)(sbyte)pan
        ];
    }

    // Windows has already applied the laptop's own scroll-direction setting to
    // the delta. iPadOS then applies "Natural Scrolling" (on by default) to
    // mouse wheels as well, which would reverse the direction a second time.
    // So the sign is flipped here to cancel that out: by default the iPad
    // scrolls the same way the laptop does. Invert scroll is for iPads with
    // Natural Scrolling turned off.
    double ScrollAmount(int delta) => (InvertScroll ? delta : -delta) / WheelDelta * ScrollSpeed;

    // Sends the whole part that fits; keeps the fraction and any overflow.
    static int Take(ref double value, int max)
    {
        var whole = (int)Math.Clamp(Math.Truncate(value), -max, max);
        value -= whole;
        return whole;
    }
}

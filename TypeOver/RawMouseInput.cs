using System.Buffers.Binary;

namespace TypeOver;

interface IMouseSink
{
    void Move(int dx, int dy);
    void Wheel(int delta);
    void Pan(int delta);
    void Button(MouseButtons button, bool down);
}

// The RAWMOUSE part of a WM_INPUT packet.
readonly record struct RawMouse(ushort Flags, ushort ButtonFlags, short ButtonData, int LastX, int LastY)
{
    public const ushort MoveAbsolute = 0x01;

    public const ushort LeftDown = 0x0001, LeftUp = 0x0002;
    public const ushort RightDown = 0x0004, RightUp = 0x0008;
    public const ushort MiddleDown = 0x0010, MiddleUp = 0x0020;
    public const ushort WheelFlag = 0x0400, HWheelFlag = 0x0800;

    const int Length = 24;

    // data is the whole RAWINPUT buffer returned by GetRawInputData.
    public static RawMouse? Parse(ReadOnlySpan<byte> data, int headerSize)
    {
        if (data.Length < headerSize + Length || BinaryPrimitives.ReadUInt32LittleEndian(data) != NativeMethods.RIM_TYPEMOUSE)
            return null;

        var mouse = data[headerSize..];
        return new RawMouse(
            BinaryPrimitives.ReadUInt16LittleEndian(mouse),
            BinaryPrimitives.ReadUInt16LittleEndian(mouse[4..]),
            BinaryPrimitives.ReadInt16LittleEndian(mouse[6..]),
            BinaryPrimitives.ReadInt32LittleEndian(mouse[12..]),
            BinaryPrimitives.ReadInt32LittleEndian(mouse[16..]));
    }
}

// A mouse wheel turn arrives both as raw input and as WM_MOUSEWHEEL, while a
// precision touchpad's two-finger scroll arrives only as WM_MOUSEWHEEL /
// WM_MOUSEHWHEEL. Raw wheel data is forwarded and remembered as credit;
// a window message already covered by that credit is skipped.
sealed class WheelDeduplicator
{
    public const long ExpiryMs = 250;

    readonly long[] _creditAt = new long[2];
    readonly int[] _credit = new int[2];

    public void OnRaw(bool horizontal, int delta, long now)
    {
        var axis = horizontal ? 1 : 0;
        Expire(axis, now);
        _credit[axis] += delta;
        _creditAt[axis] = now;
    }

    public bool ShouldForwardMessage(bool horizontal, int delta, long now)
    {
        var axis = horizontal ? 1 : 0;
        Expire(axis, now);
        var credit = _credit[axis];
        if (delta != 0 && Math.Sign(credit) == Math.Sign(delta) && Math.Abs(credit) >= Math.Abs(delta))
        {
            _credit[axis] -= delta;
            return false;
        }
        return true;
    }

    public void Reset() => Array.Clear(_credit);

    void Expire(int axis, long now)
    {
        if (now - _creditAt[axis] > ExpiryMs)
            _credit[axis] = 0;
    }
}

// Turns raw input and wheel messages into mouse sink calls.
sealed class RawMouseTranslator(IMouseSink sink)
{
    static readonly (ushort Down, ushort Up, MouseButtons Button)[] ButtonFlags =
    [
        (RawMouse.LeftDown, RawMouse.LeftUp, MouseButtons.Left),
        (RawMouse.RightDown, RawMouse.RightUp, MouseButtons.Right),
        (RawMouse.MiddleDown, RawMouse.MiddleUp, MouseButtons.Middle)
    ];

    readonly WheelDeduplicator _wheel = new();
    int? _absoluteX, _absoluteY;
    double _screenWidth = 1920, _screenHeight = 1080;

    // Call when capture starts.
    public void Reset(double screenWidth, double screenHeight)
    {
        _wheel.Reset();
        _absoluteX = _absoluteY = null;
        _screenWidth = screenWidth;
        _screenHeight = screenHeight;
    }

    public void OnRawInput(RawMouse input, long now)
    {
        if ((input.Flags & RawMouse.MoveAbsolute) != 0)
        {
            // Remote desktop, pens and some virtual devices report absolute
            // positions on a 0..65535 scale; turn them into relative motion.
            if (_absoluteX is int lastX && _absoluteY is int lastY)
            {
                var dx = (int)Math.Round((input.LastX - lastX) * _screenWidth / 65535);
                var dy = (int)Math.Round((input.LastY - lastY) * _screenHeight / 65535);
                if (dx != 0 || dy != 0)
                    sink.Move(dx, dy);
            }
            _absoluteX = input.LastX;
            _absoluteY = input.LastY;
        }
        else if (input.LastX != 0 || input.LastY != 0)
        {
            sink.Move(input.LastX, input.LastY);
        }

        foreach (var (down, up, button) in ButtonFlags)
        {
            if ((input.ButtonFlags & down) != 0)
                sink.Button(button, true);
            if ((input.ButtonFlags & up) != 0)
                sink.Button(button, false);
        }

        if ((input.ButtonFlags & RawMouse.WheelFlag) != 0)
        {
            _wheel.OnRaw(false, input.ButtonData, now);
            sink.Wheel(input.ButtonData);
        }
        if ((input.ButtonFlags & RawMouse.HWheelFlag) != 0)
        {
            _wheel.OnRaw(true, input.ButtonData, now);
            sink.Pan(input.ButtonData);
        }
    }

    public void OnWheelMessage(bool horizontal, int delta, long now)
    {
        if (!_wheel.ShouldForwardMessage(horizontal, delta, now))
            return;
        if (horizontal)
            sink.Pan(delta);
        else
            sink.Wheel(delta);
    }
}

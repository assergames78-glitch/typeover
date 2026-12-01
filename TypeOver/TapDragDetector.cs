namespace TypeOver;

// Tap, then touch-and-hold to drag, with zero added latency.
//
// iPadOS has no tap-drag for trackpads. Every report passes through to the
// iPad unchanged and immediately, so taps, double taps, pointer motion and
// gestures behave exactly as the iPad expects. The only change: after a quick
// one-finger tap, if the finger touches down again soon and then stays down
// (or starts moving), Button 1 is pressed for as long as that finger remains,
// so the iPad sees click-and-hold and moving drags. A quick second tap is left
// alone, so double taps are the iPad's own. The first action may be a tap or
// a physical click. The second is normally just a touch; pressing during it
// also drags, with the button held until the finger lifts. Not thread-safe; TouchpadSender
// serialises access.
sealed class TapDragDetector(TouchpadSource source)
{
    public const long TapMaxMs = 300;
    // A physical click keeps the finger down a little longer than a tap.
    public const long ClickMaxMs = 600;
    public const long SecondTouchWindowMs = 500;
    public const double TapMaxMoveMm = 4;
    // How long the second touch must stay down, or how far it must move,
    // before it counts as a drag rather than the second half of a double tap.
    public const long DragHoldMs = 120;
    public const double DragMoveMm = 1.5;

    enum State { Idle, FirstTouch, TapDone, SecondTouch, Dragging, Other }

    readonly double _unitsPerMmX = Math.Max(1e-6, (source.MaxX - source.MinX) / source.Geometry.WidthMm);
    readonly double _unitsPerMmY = Math.Max(1e-6, (source.MaxY - source.MinY) / source.Geometry.HeightMm);

    State _state;
    TouchContact _start;
    long _downAt, _upAt;
    bool _moved;
    bool _clicked;

    public bool Enabled { get; set; } = true;
    public bool IsDragging => _state == State.Dragging;
    public string StateName => _state.ToString();

    public TouchpadFrame Process(TouchpadFrame frame, long now)
    {
        if (!Enabled)
        {
            _state = State.Idle;
            return frame;
        }

        var touching = frame.Contacts.Where(contact => contact.Tip).ToList();
        switch (_state)
        {
            case State.Idle:
            case State.TapDone:
                if (touching.Count == 0)
                    break;
                var second = _state == State.TapDone && now - _upAt <= SecondTouchWindowMs;
                if (touching.Count == 1)
                {
                    _state = !second ? State.FirstTouch
                        : frame.Buttons != 0 ? State.Dragging
                        : State.SecondTouch;
                    _start = touching[0];
                    _downAt = now;
                    _moved = false;
                    _clicked = frame.Buttons != 0;
                }
                else
                {
                    _state = State.Other;
                }
                break;

            case State.FirstTouch:
                _clicked |= frame.Buttons != 0;
                if (touching.Count == 0)
                {
                    var limit = _clicked ? ClickMaxMs : TapMaxMs;
                    _state = !_moved && now - _downAt <= limit ? State.TapDone : State.Idle;
                    _upAt = now;
                }
                else if (touching.Count > 1 || touching[0].Id != _start.Id)
                {
                    _state = State.Other;
                }
                else
                {
                    _moved |= MovedMm(touching[0]) > TapMaxMoveMm;
                }
                break;

            case State.SecondTouch:
                if (touching.Count == 0)
                {
                    // A quick second tap: a double tap, left to the iPad.
                    _state = State.Idle;
                }
                else if (touching.Count > 1 || touching[0].Id != _start.Id)
                {
                    _state = State.Other;
                }
                else if (frame.Buttons != 0 || MovedMm(touching[0]) > DragMoveMm || now - _downAt >= DragHoldMs)
                {
                    _state = State.Dragging;
                }
                break;

            case State.Dragging:
                if (!touching.Any(contact => contact.Id == _start.Id))
                {
                    // The dragging finger lifted: this report releases the button.
                    _state = touching.Count > 0 ? State.Other : State.Idle;
                }
                break;

            case State.Other:
                if (touching.Count == 0)
                    _state = State.Idle;
                break;
        }

        return _state == State.Dragging ? frame with { Buttons = (byte)(frame.Buttons | 1) } : frame;
    }

    public void Reset() => _state = State.Idle;

    double MovedMm(TouchContact contact) => Math.Max(
        Math.Abs(contact.X - _start.X) / _unitsPerMmX,
        Math.Abs(contact.Y - _start.Y) / _unitsPerMmY);
}

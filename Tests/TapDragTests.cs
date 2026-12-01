using TypeOver;
using Xunit;

namespace TypeOver.Tests;

public sealed class TapDragTests
{
    // 100 x 50 mm touchpad, 10 units per mm.
    static readonly TouchpadSource Source = new(0, 1000, 0, 500, new TouchpadGeometry(100, 50));

    static TouchpadFrame Touch(int id, int x, int y) => new(0, 0, [new TouchContact(id, true, true, x, y)]);
    static TouchpadFrame Lift(int id, int x, int y) => new(0, 0, [new TouchContact(id, false, true, x, y)]);
    static TouchpadFrame Two() => new(0, 0, [new TouchContact(1, true, true, 100, 100), new TouchContact(2, true, true, 300, 100)]);

    // Frames always pass through; only the button may be added.
    static byte Buttons(TapDragDetector detector, TouchpadFrame frame, long now)
    {
        var output = detector.Process(frame, now);
        Assert.Equal(frame.Contacts, output.Contacts);
        Assert.Equal(frame.ScanTime, output.ScanTime);
        return output.Buttons;
    }

    [Fact]
    public void TapsPassThroughWithoutDelayOrChange()
    {
        var detector = new TapDragDetector(Source);
        Assert.Equal(0, Buttons(detector, Touch(1, 100, 100), 0));
        Assert.Equal(0, Buttons(detector, Lift(1, 100, 100), 80));
    }

    [Fact]
    public void TapThenTouchAndHoldDragsUntilLift()
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Touch(1, 100, 100), 0);
        Buttons(detector, Lift(1, 100, 100), 100);              // quick tap, sent as is

        Assert.Equal(0, Buttons(detector, Touch(2, 102, 100), 250));   // could still be a double tap
        Assert.Equal(1, Buttons(detector, Touch(2, 102, 100), 400));   // held 150 ms: button down
        Assert.Equal(1, Buttons(detector, Touch(2, 600, 300), 700));   // dragging
        Assert.True(detector.IsDragging);
        Assert.Equal(0, Buttons(detector, Lift(2, 600, 300), 800));    // lift releases
        Assert.False(detector.IsDragging);
    }

    [Fact]
    public void TapThenTouchAndMoveDragsImmediately()
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Touch(1, 100, 100), 0);
        Buttons(detector, Lift(1, 100, 100), 100);
        Buttons(detector, Touch(2, 100, 100), 200);
        Assert.Equal(1, Buttons(detector, Touch(2, 120, 100), 220));   // moved 2 mm
    }

    [Fact]
    public void PhysicalClickThenTouchAndHoldDrags()
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Touch(1, 100, 100), 0);
        Assert.Equal(1, Buttons(detector, Touch(1, 100, 100) with { Buttons = 1 }, 120));  // real click, passed through
        Buttons(detector, Touch(1, 100, 100), 250);
        Buttons(detector, Lift(1, 100, 100), 330);

        Buttons(detector, Touch(2, 100, 100), 450);
        Assert.Equal(1, Buttons(detector, Touch(2, 100, 100), 600));    // resting finger: drag
        Assert.Equal(0, Buttons(detector, Lift(2, 100, 100), 700));
    }

    [Fact]
    public void PressingDuringTheSecondTouchAlsoDragsUntilLift()
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Touch(1, 100, 100), 0);
        Buttons(detector, Lift(1, 100, 100), 100);
        Assert.Equal(1, Buttons(detector, Touch(2, 100, 100) with { Buttons = 1 }, 200));
        Assert.Equal(1, Buttons(detector, Touch(2, 300, 100), 400));    // press released, still dragging
        Assert.Equal(0, Buttons(detector, Lift(2, 300, 100), 500));
    }

    [Fact]
    public void PressingDuringAQuickSecondTouchAlsoDrags()
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Touch(1, 100, 100), 0);
        Buttons(detector, Lift(1, 100, 100), 100);
        Assert.Equal(0, Buttons(detector, Touch(2, 100, 100), 150));
        Assert.Equal(1, Buttons(detector, Touch(2, 100, 100) with { Buttons = 1 }, 180));
        Assert.True(detector.IsDragging);
    }

    [Fact]
    public void GenerousTimingStillCountsAsTapThenDrag()
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Touch(1, 100, 100), 0);
        Buttons(detector, Touch(1, 135, 100), 150);                     // 3.5 mm wobble
        Buttons(detector, Lift(1, 135, 100), 290);                      // 290 ms tap
        Buttons(detector, Touch(2, 100, 100), 760);                     // 470 ms later
        Assert.Equal(1, Buttons(detector, Touch(2, 100, 100), 885));    // held 125 ms
    }

    [Fact]
    public void DoubleTapIsLeftToTheIPad()
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Touch(1, 100, 100), 0);
        Buttons(detector, Lift(1, 100, 100), 90);
        Assert.Equal(0, Buttons(detector, Touch(2, 100, 100), 180));
        Assert.Equal(0, Buttons(detector, Touch(2, 101, 100), 230));
        Assert.Equal(0, Buttons(detector, Lift(2, 101, 100), 270));
        Assert.False(detector.IsDragging);
    }

    [Theory]
    [InlineData(400, 10, 300)]   // first touch too long to be a tap
    [InlineData(100, 50, 300)]   // first touch moved 5 mm
    [InlineData(100, 10, 600)]   // second touch too late
    public void OrdinaryTouchesNeverDrag(long firstTouchMs, int firstMoveUnits, long secondTouchAfter)
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Touch(1, 100, 100), 0);
        Buttons(detector, Touch(1, 100 + firstMoveUnits, 100), firstTouchMs / 2);
        Buttons(detector, Lift(1, 100 + firstMoveUnits, 100), firstTouchMs);

        var second = firstTouchMs + secondTouchAfter;
        Assert.Equal(0, Buttons(detector, Touch(2, 100, 100), second));
        Assert.Equal(0, Buttons(detector, Touch(2, 400, 100), second + 300));
    }

    [Fact]
    public void TwoFingerTapsDoNotStartADrag()
    {
        var detector = new TapDragDetector(Source);
        Buttons(detector, Two(), 0);
        Buttons(detector, new TouchpadFrame(0, 0, []), 100);
        Buttons(detector, Touch(3, 100, 100), 200);
        Assert.Equal(0, Buttons(detector, Touch(3, 400, 100), 500));
    }

    [Fact]
    public void DisabledPassesFramesThrough()
    {
        var detector = new TapDragDetector(Source) { Enabled = false };
        Buttons(detector, Touch(1, 100, 100), 0);
        Buttons(detector, Lift(1, 100, 100), 100);
        Buttons(detector, Touch(2, 100, 100), 200);
        Assert.Equal(0, Buttons(detector, Touch(2, 100, 100), 500));
    }

    [Fact]
    public async Task SenderDeliversDragPressAndReleaseEvenWhenLinkIsBusy()
    {
        var gate = new TaskCompletionSource();
        List<byte[]> sent = [];
        var sender = new TouchpadSender(Source, async report =>
        {
            sent.Add(report);
            await gate.Task;
        });
        sender.Start();
        TouchpadInput Input(int scan, bool tip, int id, int x) => new(1, scan, 0, [new TouchContact(id, tip, true, x, 100)]);

        sender.OnInput(Input(1, true, 1, 100), 0);
        sender.OnInput(Input(2, false, 1, 100), 100);
        sender.OnInput(Input(3, true, 2, 100), 200);
        sender.OnInput(Input(4, true, 2, 100), 400);   // held: button down
        sender.OnInput(Input(5, true, 2, 300), 450);   // dragging
        sender.OnInput(Input(6, false, 2, 300), 500);  // lift: button up
        gate.SetResult();
        await sender.DrainAsync();

        var buttons = sent.Select(report => (int)report[2]).ToList();
        Assert.Contains(1, buttons);
        Assert.Equal(0, buttons[^1]);
    }
}

using TypeOver;
using Xunit;

namespace TypeOver.Tests;

public sealed class MouseReportTests
{
    [Fact]
    public void BuildsLittleEndianSignedReport()
    {
        var report = MouseAccumulator.Build(MouseButtons.Left | MouseButtons.Middle, -2, 300, -1, 5);
        Assert.Equal(new byte[] { 0x05, 0xfe, 0xff, 0x2c, 0x01, 0xff, 0x05 }, report);
    }

    [Fact]
    public void BuildClampsToFieldRanges()
    {
        var report = MouseAccumulator.Build(MouseButtons.None, 100000, -100000, 500, -500);
        Assert.Equal(new byte[] { 0, 0xff, 0x7f, 0x01, 0x80, 0x7f, 0x81 }, report);
    }

    [Fact]
    public void AccumulatesDeltasIntoOneReport()
    {
        var mouse = new MouseAccumulator();
        mouse.AddMotion(3, -4);
        mouse.AddMotion(2, 1);
        Assert.Equal(MouseAccumulator.Build(MouseButtons.None, 5, -3, 0, 0), mouse.TakeReport());
        Assert.Null(mouse.TakeReport());
    }

    [Fact]
    public void CarriesOverflowIntoNextReport()
    {
        var mouse = new MouseAccumulator();
        mouse.AddMotion(40000, 0);
        mouse.AddWheel(200 * 120);
        Assert.Equal(MouseAccumulator.Build(MouseButtons.None, 32767, 0, -127, 0), mouse.TakeReport());
        Assert.Equal(MouseAccumulator.Build(MouseButtons.None, 40000 - 32767, 0, -73, 0), mouse.TakeReport());
        Assert.Null(mouse.TakeReport());
    }

    [Fact]
    public void CarriesFractionsFromSpeedScaling()
    {
        var mouse = new MouseAccumulator { PointerSpeed = 0.5 };
        mouse.AddMotion(1, 1);
        Assert.Null(mouse.TakeReport());
        mouse.AddMotion(1, 1);
        Assert.Equal(MouseAccumulator.Build(MouseButtons.None, 1, 1, 0, 0), mouse.TakeReport());
    }

    [Fact]
    public void PrecisionTouchpadWheelDeltasAddUpToNotches()
    {
        var mouse = new MouseAccumulator();
        for (var i = 0; i < 4; i++)
            mouse.AddWheel(30);
        mouse.AddPan(-120);
        // Sign flipped to cancel iPadOS Natural Scrolling (see ScrollAmount).
        Assert.Equal(MouseAccumulator.Build(MouseButtons.None, 0, 0, -1, 1), mouse.TakeReport());
    }

    [Fact]
    public void ScrollSpeedAndInversionApplyToWheelAndPan()
    {
        var mouse = new MouseAccumulator { ScrollSpeed = 2, InvertScroll = true };
        mouse.AddWheel(120);
        mouse.AddPan(-240);
        Assert.Equal(MouseAccumulator.Build(MouseButtons.None, 0, 0, 2, -4), mouse.TakeReport());
    }

    [Fact]
    public void ButtonChangesProduceReportsOnlyWhenStateChanges()
    {
        var mouse = new MouseAccumulator();
        Assert.True(mouse.SetButton(MouseButtons.Right, true));
        Assert.False(mouse.SetButton(MouseButtons.Right, true));
        Assert.Equal(MouseAccumulator.Build(MouseButtons.Right, 0, 0, 0, 0), mouse.TakeReport());
        Assert.Null(mouse.TakeReport());
        mouse.SetButton(MouseButtons.Right, false);
        Assert.Equal(new byte[7], mouse.TakeReport());
    }

    [Fact]
    public void MotionThatMissesTwoBlockedTicksIsDropped()
    {
        var mouse = new MouseAccumulator();
        mouse.AddMotion(5, 5);
        mouse.TickBlocked();
        Assert.True(mouse.HasMotion);
        mouse.TickBlocked();
        Assert.False(mouse.HasMotion);
        Assert.Null(mouse.TakeReport());
    }

    [Fact]
    public void MotionBlockedOnceIsStillSent()
    {
        var mouse = new MouseAccumulator();
        mouse.AddMotion(5, 0);
        mouse.TickBlocked();
        mouse.AddMotion(1, 0);
        Assert.Equal(MouseAccumulator.Build(MouseButtons.None, 6, 0, 0, 0), mouse.TakeReport());
        mouse.AddMotion(2, 0);
        mouse.TickBlocked();
        Assert.True(mouse.HasMotion);
    }

    [Fact]
    public void DroppingStaleMotionKeepsHeldButtons()
    {
        var mouse = new MouseAccumulator();
        mouse.SetButton(MouseButtons.Left, true);
        mouse.AddMotion(9, 9);
        mouse.TickBlocked();
        mouse.TickBlocked();
        Assert.Equal(MouseAccumulator.Build(MouseButtons.Left, 0, 0, 0, 0), mouse.TakeReport());
    }

    [Fact]
    public async Task SenderSendsButtonsImmediatelyAndMovementOnTick()
    {
        List<byte[]> sent = [];
        var sender = new MouseSender(report =>
        {
            sent.Add(report);
            return Task.CompletedTask;
        });
        sender.Start(runTimer: false);

        sender.Move(4, 2);
        Assert.Empty(sent);
        await sender.ButtonAsync(MouseButtons.Left, true);
        Assert.Equal(MouseAccumulator.Build(MouseButtons.Left, 4, 2, 0, 0), Assert.Single(sent));

        sender.Move(-1, 0);
        sender.Wheel(120);
        await sender.TickAsync();
        Assert.Equal(MouseAccumulator.Build(MouseButtons.Left, -1, 0, -1, 0), sent[^1]);

        await sender.TickAsync();
        Assert.Equal(2, sent.Count);
    }

    [Fact]
    public async Task SenderDropsMovementWhileLinkStaysBusy()
    {
        var gate = new TaskCompletionSource();
        List<byte[]> sent = [];
        var sender = new MouseSender(async report =>
        {
            sent.Add(report);
            await gate.Task;
        });
        sender.Start(runTimer: false);

        sender.Move(1, 0);
        var inFlight = sender.TickAsync();
        sender.Move(50, 50);
        await sender.TickAsync();   // busy: motion marked late
        await sender.TickAsync();   // busy again: motion dropped
        gate.SetResult();
        await inFlight;
        await sender.TickAsync();

        Assert.Single(sent);
    }

    [Fact]
    public async Task SenderIgnoresInputWhenStoppedAndReleaseSendsZeros()
    {
        List<byte[]> sent = [];
        var sender = new MouseSender(report =>
        {
            sent.Add(report);
            return Task.CompletedTask;
        });
        sender.Start(runTimer: false);
        await sender.ButtonAsync(MouseButtons.Left, true);
        sender.Move(10, 10);
        sender.Stop();

        sender.Move(5, 5);
        await sender.ButtonAsync(MouseButtons.Right, true);
        await sender.TickAsync();
        Assert.True(await sender.SendReleaseAsync());

        Assert.Equal(2, sent.Count);
        Assert.Equal(new byte[7], sent[^1]);
    }

    [Fact]
    public void RawMouseParsesRelativeMotionButtonsAndWheel()
    {
        const int header = 24;
        var data = new byte[header + 24];
        BitConverter.GetBytes((ushort)0).CopyTo(data, header);
        BitConverter.GetBytes((ushort)(RawMouse.LeftDown | RawMouse.WheelFlag)).CopyTo(data, header + 4);
        BitConverter.GetBytes((short)-120).CopyTo(data, header + 6);
        BitConverter.GetBytes(-7).CopyTo(data, header + 12);
        BitConverter.GetBytes(3).CopyTo(data, header + 16);

        var parsed = RawMouse.Parse(data, header);

        Assert.Equal(new RawMouse(0, RawMouse.LeftDown | RawMouse.WheelFlag, -120, -7, 3), parsed);
        data[0] = 1; // keyboard
        Assert.Null(RawMouse.Parse(data, header));
    }

    [Fact]
    public void TranslatorForwardsRawInputAndDeduplicatesWheelMessages()
    {
        var sink = new RecordingSink();
        var translator = new RawMouseTranslator(sink);
        translator.Reset(1920, 1080);

        translator.OnRawInput(new RawMouse(0, RawMouse.LeftDown | RawMouse.RightUp | RawMouse.WheelFlag, 120, 2, -3), now: 0);
        translator.OnWheelMessage(false, 120, now: 1);    // same notch as the raw wheel: skipped
        translator.OnWheelMessage(false, 40, now: 2);     // touchpad scroll: forwarded
        translator.OnWheelMessage(true, -60, now: 3);     // touchpad pan: forwarded

        Assert.Equal(
            ["move 2,-3", "Left down", "Right up", "wheel 120", "wheel 40", "pan -60"],
            sink.Events);
    }

    [Fact]
    public void TranslatorConvertsAbsoluteInputToRelative()
    {
        var sink = new RecordingSink();
        var translator = new RawMouseTranslator(sink);
        translator.Reset(65535, 65535);

        translator.OnRawInput(new RawMouse(RawMouse.MoveAbsolute, 0, 0, 1000, 1000), 0);
        translator.OnRawInput(new RawMouse(RawMouse.MoveAbsolute, 0, 0, 1010, 990), 1);

        Assert.Equal(["move 10,-10"], sink.Events);
    }

    sealed class RecordingSink : IMouseSink
    {
        public List<string> Events { get; } = [];
        public void Move(int dx, int dy) => Events.Add($"move {dx},{dy}");
        public void Wheel(int delta) => Events.Add($"wheel {delta}");
        public void Pan(int delta) => Events.Add($"pan {delta}");
        public void Button(MouseButtons button, bool down) => Events.Add($"{button} {(down ? "down" : "up")}");
    }
}

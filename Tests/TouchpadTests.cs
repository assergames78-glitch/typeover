using TypeOver;
using Xunit;

namespace TypeOver.Tests;

public sealed class TouchpadTests
{
    // Source range equal to Apple's example trackpad, so coordinates pass through unscaled.
    static readonly TouchpadSource AppleExample = new(
        0, TouchpadGeometry.Default.LogicalMaxX, 0, TouchpadGeometry.Default.LogicalMaxY, TouchpadGeometry.Default);

    static TouchContact Down(int id, int x, int y) => new(id, true, true, x, y);
    static TouchContact Up(int id, int x, int y) => new(id, false, true, x, y);
    static TouchpadFrame Frame(int scan, byte buttons, params TouchContact[] contacts) => new(scan, buttons, contacts);

    // Apple's example coordinates are in the iPad's frame; the laptop's Y runs
    // the other way, so these helpers give the matching laptop contact.
    static TouchContact D(int id, int x, int y) => Down(id, x, AppleExample.MaxY - y);
    static TouchContact U(int id, int x, int y) => Up(id, x, AppleExample.MaxY - y);

    static byte[] Hex(string hex) => Convert.FromHexString(hex.Replace(" ", ""));

    // Apple Accessory Design Guidelines 14.3.3, without the report ID byte and
    // truncated from five contacts to TypeOver's four.
    static byte[] Apple(string fullReport) => Hex(fullReport)[1..(1 + HidReportMap.TouchpadInputLength)];

    [Fact]
    public void ReproducesAppleExampleReports()
    {
        var builder = new TouchpadReportBuilder(AppleExample);

        // 1. Two contacts are made on the surface.
        Assert.Equal(Apple("03000000 0300100F 0700C016 00000000 00000000 00000000"),
            builder.Build(Frame(0x0000, 0, D(10, 0, 241), D(20, 0, 364))).Report);
        // 2. Both move along X.
        Assert.Equal(Apple("03A70000 0314110F 0714C116 00000000 00000000 00000000"),
            builder.Build(Frame(0x00a7, 0, D(10, 276, 241), D(20, 276, 364))).Report);
        // 3. They keep moving.
        Assert.Equal(Apple("034E0100 0328120F 0728C216 00000000 00000000 00000000"),
            builder.Build(Frame(0x014e, 0, D(10, 552, 241), D(20, 552, 364))).Report);
        // 4. One contact is removed: Confidence still 1, coordinates unchanged.
        Assert.Equal(Apple("03F50100 0328120F 0628C216 00000000 00000000 00000000"),
            builder.Build(Frame(0x01f5, 0, D(10, 552, 241), U(20, 0, 0))).Report);
        // 5. The removed contact is zeroed; the other moves to the centre.
        Assert.Equal(Apple("039C0200 0328F212 00000000 00000000 00000000 00000000"),
            builder.Build(Frame(0x029c, 0, D(10, 552, 303))).Report);
        // 6. Button 1 is clicked.
        Assert.Equal(Apple("03430301 0328F212 00000000 00000000 00000000 00000000"),
            builder.Build(Frame(0x0343, 1, D(10, 552, 303))).Report);
        // 7. Button released and the contact lifted.
        Assert.Equal(Apple("03EA0300 0228F212 00000000 00000000 00000000 00000000"),
            builder.Build(Frame(0x03ea, 0, U(10, 552, 303))).Report);
    }

    [Fact]
    public void MarksTouchDownsAndLiftsAsTransitions()
    {
        var builder = new TouchpadReportBuilder(AppleExample);
        Assert.True(builder.Build(Frame(0, 0, Down(1, 5, 5))).Transition);
        Assert.False(builder.Build(Frame(1, 0, Down(1, 6, 5))).Transition);
        Assert.True(builder.Build(Frame(2, 0, Up(1, 6, 5))).Transition);
    }

    [Fact]
    public void ScalesLaptopCoordinatesToTheIPadRange()
    {
        var source = new TouchpadSource(100, 3100, 0, 2000, new TouchpadGeometry(100, 60));
        var builder = new TouchpadReportBuilder(source);
        var report = builder.Build(Frame(0, 0, Down(1, 3100, 1000))).Report;

        var x = report[4] | ((report[5] & 0x0f) << 8);
        var y = (report[5] >> 4) | (report[6] << 4);
        Assert.Equal(source.Geometry.LogicalMaxX, x);
        // Y is flipped for the iPad (see YIsFlippedForTheIPad...).
        Assert.Equal(source.Geometry.LogicalMaxY - (int)Math.Round(source.Geometry.LogicalMaxY / 2.0), y);
    }

    [Fact]
    public void YIsFlippedForTheIPadAndReverseOptionsMirrorEachAxis()
    {
        var source = new TouchpadSource(0, 1000, 0, 1000, new TouchpadGeometry(100, 60));
        static (int X, int Y) At(TouchpadReportBuilder builder)
        {
            var report = builder.Build(Frame(0, 0, Down(1, 0, 0))).Report;
            return (report[4] | ((report[5] & 0x0f) << 8), (report[5] >> 4) | (report[6] << 4));
        }

        // Laptop top-left corner becomes the iPad's top-left, whose Y is at the far end.
        Assert.Equal((0, source.Geometry.LogicalMaxY), At(new TouchpadReportBuilder(source)));
        Assert.Equal((0, 0), At(new TouchpadReportBuilder(source) { FlipY = true }));
        Assert.Equal((source.Geometry.LogicalMaxX, source.Geometry.LogicalMaxY), At(new TouchpadReportBuilder(source) { FlipX = true }));
    }

    [Fact]
    public void VanishedContactIsLiftedThenCleared()
    {
        var builder = new TouchpadReportBuilder(AppleExample);
        builder.Build(Frame(0, 0, Down(7, 10, 10), Down(8, 20, 20)));

        var lifted = builder.Build(Frame(1, 0, Down(7, 11, 10))).Report;
        Assert.Equal(0x06, lifted[7]); // slot 1: tip 0, confidence 1, index 1

        var cleared = builder.Build(Frame(2, 0, Down(7, 12, 10))).Report;
        Assert.Equal(new byte[4], cleared[7..11]);
    }

    [Fact]
    public void IgnoresContactsBeyondFourAndUnknownLifts()
    {
        var builder = new TouchpadReportBuilder(AppleExample);
        var report = builder.Build(Frame(0, 0,
            Down(1, 1, 1), Down(2, 2, 2), Down(3, 3, 3), Down(4, 4, 4), Down(5, 5, 5), Up(9, 0, 0))).Report;
        Assert.Equal(HidReportMap.TouchpadInputLength, report.Length);
        for (var slot = 0; slot < 4; slot++)
            Assert.Equal((byte)(0x03 | (slot << 2)), report[3 + 4 * slot]);
    }

    [Fact]
    public void ReleaseLiftsTouchingContactsThenSendsZeros()
    {
        var builder = new TouchpadReportBuilder(AppleExample);
        builder.Build(Frame(0, 1, Down(1, 100, 100)));

        var reports = builder.BuildRelease(5);

        Assert.Equal(2, reports.Count);
        Assert.Equal(0x02, reports[0][3]);  // tip cleared, confidence kept
        Assert.Equal(0, reports[0][2]);     // buttons released
        Assert.Equal(new byte[HidReportMap.TouchpadInputLength], reports[1]);
        Assert.False(builder.HasContacts);
        Assert.Single(builder.BuildRelease(6));  // nothing touching: just zeros
    }

    [Fact]
    public void AssemblerJoinsHybridModeReports()
    {
        var assembler = new TouchpadFrameAssembler();
        var filler = new TouchContact(0, false, false, 0, 0);

        Assert.Null(assembler.Add(new TouchpadInput(3, 50, 0, [Down(1, 1, 1), Down(2, 2, 2)])));
        var frame = assembler.Add(new TouchpadInput(0, 0, 1, [Down(3, 3, 3), filler]));

        Assert.NotNull(frame);
        Assert.Equal(50, frame.ScanTime);
        Assert.Equal(1, frame.Buttons);
        Assert.Equal([1, 2, 3], frame.Contacts.Select(c => c.Id));
    }

    [Fact]
    public void AssemblerSkipsFillerAndRestartsOnLostReports()
    {
        var assembler = new TouchpadFrameAssembler();
        var filler = new TouchContact(0, false, false, 0, 0);

        var single = assembler.Add(new TouchpadInput(1, 10, 0, [Down(4, 1, 1), filler, filler]));
        Assert.Equal([4], single!.Contacts.Select(c => c.Id));

        Assert.Null(assembler.Add(new TouchpadInput(3, 20, 0, [Down(1, 1, 1)])));
        // The continuation was lost; a new frame starts.
        var next = assembler.Add(new TouchpadInput(1, 30, 0, [Down(1, 2, 2)]));
        Assert.Equal(30, next!.ScanTime);
        Assert.Single(next.Contacts);
    }

    [Fact]
    public async Task SenderCoalescesMovementButKeepsTransitions()
    {
        var gate = new TaskCompletionSource();
        List<byte[]> sent = [];
        var sender = new TouchpadSender(AppleExample, async report =>
        {
            sent.Add(report);
            await gate.Task;
        });
        sender.Start();

        sender.OnInput(new TouchpadInput(1, 1, 0, [Down(1, 10, 10)]));   // touch down: in flight
        sender.OnInput(new TouchpadInput(1, 2, 0, [Down(1, 11, 10)]));   // move
        sender.OnInput(new TouchpadInput(1, 3, 0, [Down(1, 12, 10)]));   // move: replaces the previous one
        sender.OnInput(new TouchpadInput(1, 4, 0, [Up(1, 12, 10)]));     // lift: kept
        gate.SetResult();
        await sender.DrainAsync();

        Assert.Equal([1, 3, 4], sent.Select(r => (int)r[0]));
        Assert.Equal(0x02, sent[^1][3]);
    }

    [Fact]
    public async Task SenderReleaseLiftsFingersAndIgnoresInputAfterStop()
    {
        List<byte[]> sent = [];
        var sender = new TouchpadSender(AppleExample, report =>
        {
            sent.Add(report);
            return Task.CompletedTask;
        });
        sender.Start();
        sender.OnInput(new TouchpadInput(1, 1, 0, [Down(1, 10, 10)]));
        await sender.DrainAsync();
        sender.Stop();
        sender.OnInput(new TouchpadInput(1, 2, 0, [Down(1, 20, 10)]));

        Assert.True(await sender.SendReleaseAsync());

        Assert.Equal(3, sent.Count);
        Assert.Equal(0x02, sent[1][3]);
        Assert.Equal(new byte[HidReportMap.TouchpadInputLength], sent[2]);
    }

    [Fact]
    public void GeometryUsesTenthsOfMillimetresAndTwelveBitLogicalRange()
    {
        Assert.Equal(921, TouchpadGeometry.Default.PhysicalMaxX);
        Assert.Equal(506, TouchpadGeometry.Default.PhysicalMaxY);
        Assert.Equal(1110, TouchpadGeometry.Default.LogicalMaxX);
        Assert.Equal(4095, new TouchpadGeometry(500, 400).LogicalMaxX);
    }
}

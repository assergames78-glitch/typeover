using TypeOver;
using Xunit;
using static TypeOver.NativeMethods;

namespace TypeOver.Tests;

public sealed class CursorClipTests
{
    // 1920x1080 monitor with a 48px taskbar at the bottom.
    static readonly RECT Monitor = R(0, 0, 1920, 1080);
    static readonly RECT WorkArea = R(0, 0, 1920, 1032);

    static RECT R(int left, int top, int right, int bottom) =>
        new() { Left = left, Top = top, Right = right, Bottom = bottom };

    static (int, int, int, int) T(RECT r) => (r.Left, r.Top, r.Right, r.Bottom);

    [Fact]
    public void WindowInMiddleOfScreenClipsToClientArea()
    {
        var clip = CursorClip.Compute(R(500, 300, 1100, 800), Monitor, WorkArea);
        Assert.Equal((500, 300, 1100, 800), T(clip));
    }

    [Fact]
    public void WindowOverlappingTaskbarNeverLetsCursorReachIt()
    {
        var clip = CursorClip.Compute(R(500, 700, 1100, 1080), Monitor, WorkArea);
        Assert.Equal((500, 700, 1100, 1032), T(clip));
    }

    [Fact]
    public void MaximizedWindowStaysAwayFromScreenEdges()
    {
        // With an auto-hide taskbar the work area is the whole monitor; touching
        // the bottom edge would pop the taskbar up.
        var clip = CursorClip.Compute(R(-8, -8, 1928, 1088), Monitor, Monitor);
        var m = CursorClip.EdgeMargin;
        Assert.Equal((m, m, 1920 - m, 1080 - m), T(clip));
    }

    [Fact]
    public void TaskbarOnLeftIsExcluded()
    {
        var clip = CursorClip.Compute(R(0, 100, 800, 600), Monitor, R(48, 0, 1920, 1080));
        Assert.Equal(48, clip.Left);
    }

    [Fact]
    public void WindowBehindTaskbarFallsBackToSafeCenter()
    {
        var clip = CursorClip.Compute(R(500, 1040, 1100, 1300), Monitor, WorkArea);
        Assert.True(clip.Bottom <= WorkArea.Bottom - CursorClip.EdgeMargin);
        Assert.True(clip.Right - clip.Left > 0 && clip.Bottom - clip.Top > 0);
    }
}

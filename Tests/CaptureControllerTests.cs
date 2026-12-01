using TypeOver;
using Xunit;

namespace TypeOver.Tests;

public sealed class CaptureControllerTests
{
    // Names rather than values: CaptureExitReason is internal to the app.
    public static TheoryData<string> ExitReasons()
    {
        var data = new TheoryData<string>();
        foreach (var reason in Enum.GetValues<CaptureExitReason>())
            if (reason != CaptureExitReason.None)
                data.Add(reason.ToString());
        return data;
    }

    [Theory]
    [MemberData(nameof(ExitReasons))]
    public void EveryExitPathReleasesClipAndSendsReleaseReports(string reasonName)
    {
        var reason = Enum.Parse<CaptureExitReason>(reasonName);
        var host = new FakeHost();
        var capture = new CaptureController(host);
        Assert.True(capture.Start(trackpad: true));
        Assert.True(host.Clipped);
        Assert.True(capture.IsForwardingTrackpad);

        Assert.True(capture.Stop(reason));

        Assert.False(capture.IsCapturing);
        Assert.False(capture.IsForwardingTrackpad);
        Assert.False(host.Clipped);
        Assert.False(host.Forwarding);
        Assert.Equal(1, host.ReleaseReports);
        Assert.Equal((false, reason), host.Changes[^1]);
        Assert.Equal(reason, capture.LastExitReason);
    }

    [Theory]
    [MemberData(nameof(ExitReasons))]
    public void ExitStillCompletesWhenEarlierStepsThrow(string reasonName)
    {
        var reason = Enum.Parse<CaptureExitReason>(reasonName);
        var host = new FakeHost { ThrowOnEndForwarding = true, ThrowOnSendRelease = true };
        var capture = new CaptureController(host);
        capture.Start(trackpad: true);

        capture.Stop(reason);

        Assert.False(capture.IsCapturing);
        Assert.False(host.Clipped);
        Assert.Equal(1, host.ReleaseReports);
        Assert.Equal((false, reason), host.Changes[^1]);
    }

    [Fact]
    public void StopWhenNotCapturingStillReleasesClipButSendsNothing()
    {
        var host = new FakeHost { Clipped = true };
        var capture = new CaptureController(host);

        Assert.False(capture.Stop(CaptureExitReason.Deactivated));

        Assert.False(host.Clipped);
        Assert.Equal(0, host.ReleaseReports);
        Assert.Empty(host.Changes);
    }

    [Fact]
    public void KeyboardOnlyCaptureDoesNotClipCursor()
    {
        var host = new FakeHost();
        var capture = new CaptureController(host);
        capture.Start(trackpad: false);
        Assert.False(host.Clipped);
        Assert.False(capture.IsForwardingTrackpad);
        capture.Stop(CaptureExitReason.Escape);
        Assert.Equal(1, host.ReleaseReports);
    }

    [Fact]
    public void CaptureDoesNotRestartOnItsOwnAfterRegainingFocus()
    {
        var host = new FakeHost();
        var capture = new CaptureController(host);
        capture.Start(trackpad: true);
        capture.Stop(CaptureExitReason.Deactivated);   // e.g. Ctrl+Alt+Del
        Assert.Equal(1, host.ClipCalls);
        Assert.False(capture.IsCapturing);

        // Only an explicit Start (Enter) clips again.
        capture.Start(trackpad: true);
        Assert.Equal(2, host.ClipCalls);
        Assert.True(host.Clipped);
    }

    [Fact]
    public void ConcurrentStopsSendReleaseReportsExactlyOnce()
    {
        for (var round = 0; round < 200; round++)
        {
            var host = new FakeHost();
            var capture = new CaptureController(host);
            capture.Start(trackpad: true);
            using var go = new ManualResetEventSlim();
            var threads = Enumerable.Range(0, 4).Select(i => new Thread(() =>
            {
                go.Wait();
                capture.Stop(i % 2 == 0 ? CaptureExitReason.Watchdog : CaptureExitReason.Escape);
            })).ToList();
            threads.ForEach(t => t.Start());
            go.Set();
            threads.ForEach(t => t.Join());

            Assert.False(capture.IsCapturing);
            Assert.False(host.Clipped);
            Assert.Equal(1, host.ReleaseReports);
        }
    }

    [Fact]
    public void FailedStartReleasesEverything()
    {
        var host = new FakeHost { ThrowOnBeginForwarding = true };
        var capture = new CaptureController(host);

        Assert.Throws<InvalidOperationException>(() => capture.Start(trackpad: true));

        Assert.False(capture.IsCapturing);
        Assert.False(host.Clipped);
        Assert.Equal(1, host.ReleaseReports);
    }

    [Fact]
    public void WatchdogStopsCaptureWhenHeartbeatIsStale()
    {
        var host = new FakeHost();
        var capture = new CaptureController(host);
        capture.Start(trackpad: true);
        var watchdog = new Watchdog(() => capture.IsCapturing,
            () => capture.Stop(CaptureExitReason.Watchdog), TimeSpan.FromSeconds(2), now: 0);

        watchdog.Beat(1000);
        Assert.False(watchdog.Check(3000));
        Assert.True(capture.IsCapturing);

        Assert.True(watchdog.Check(3001));
        Assert.False(capture.IsCapturing);
        Assert.False(host.Clipped);
        Assert.Equal(1, host.ReleaseReports);
        Assert.Equal(CaptureExitReason.Watchdog, capture.LastExitReason);

        // Idle: no capture, nothing to do.
        Assert.False(watchdog.Check(10000));
    }

    [Fact]
    public void WatchdogThreadFreesCursorWhileTheCallingThreadIsBlocked()
    {
        var host = new FakeHost();
        var capture = new CaptureController(host);
        capture.Start(trackpad: true);
        using var watchdog = new Watchdog(() => capture.IsCapturing,
            () => capture.Stop(CaptureExitReason.Watchdog), TimeSpan.FromMilliseconds(100), Environment.TickCount64);

        watchdog.StartThread(TimeSpan.FromMilliseconds(20));
        // Simulate a hung UI thread: no beats.
        var deadline = Environment.TickCount64 + 5000;
        while (capture.IsCapturing && Environment.TickCount64 < deadline)
            Thread.Sleep(10);

        Assert.False(capture.IsCapturing);
        Assert.False(host.Clipped);
        Assert.Equal(1, host.ReleaseReports);
        Assert.NotEqual(Environment.CurrentManagedThreadId, host.ReleaseCursorThread);
    }

    sealed class FakeHost : ICaptureHost
    {
        public bool Clipped { get; set; }
        public bool Forwarding { get; private set; }
        public int ClipCalls { get; private set; }
        public int ReleaseCursorThread { get; private set; }
        int _releaseReports;
        public int ReleaseReports => Volatile.Read(ref _releaseReports);
        public List<(bool, CaptureExitReason)> Changes { get; } = [];
        public bool ThrowOnBeginForwarding { get; init; }
        public bool ThrowOnEndForwarding { get; init; }
        public bool ThrowOnSendRelease { get; init; }

        public void BeginForwarding(bool trackpad)
        {
            if (ThrowOnBeginForwarding)
                throw new InvalidOperationException("boom");
            Forwarding = true;
        }

        public bool ClipCursor()
        {
            ClipCalls++;
            return Clipped = true;
        }

        public void ReleaseCursor()
        {
            Clipped = false;
            ReleaseCursorThread = Environment.CurrentManagedThreadId;
        }

        public void EndForwarding()
        {
            Forwarding = false;
            if (ThrowOnEndForwarding)
                throw new InvalidOperationException("boom");
        }

        public void SendReleaseReports()
        {
            Interlocked.Increment(ref _releaseReports);
            if (ThrowOnSendRelease)
                throw new InvalidOperationException("boom");
        }

        public void CaptureChanged(bool capturing, CaptureExitReason reason)
        {
            lock (Changes)
                Changes.Add((capturing, reason));
        }
    }
}

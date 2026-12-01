namespace TypeOver;

enum CaptureExitReason
{
    None,
    Escape,
    Hotkey,
    Deactivated,
    Watchdog,
    Disconnected,
    WindowClosed,
    UnhandledException,
    CursorClipLost,
    UserClick
}

// Platform side effects of capture. Release methods may be called from any
// thread (the watchdog calls them while the UI thread is hung).
interface ICaptureHost
{
    // Starts forwarding input (flush timer, hotkey). Called on the UI thread.
    void BeginForwarding(bool trackpad);

    // Confines the laptop cursor to the window. Called on the UI thread.
    bool ClipCursor();

    // Frees the laptop cursor. Must be safe from any thread.
    void ReleaseCursor();

    // Stops forwarding input and forgets pending movement. Any thread.
    void EndForwarding();

    // Sends an empty keyboard report and an all-zero mouse report. Any thread.
    void SendReleaseReports();

    // Notification for the UI; the host marshals to the UI thread itself.
    void CaptureChanged(bool capturing, CaptureExitReason reason);
}

// Capture state machine. Every exit path goes through Stop, which always
// releases the cursor clip and, if capture was active, stops forwarding and
// sends release reports. Each step is isolated so one failure can't skip the
// others, and the transition happens exactly once even when the watchdog and
// the UI thread race.
sealed class CaptureController
{
    readonly ICaptureHost _host;
    int _capturing;
    volatile bool _trackpad;

    public CaptureController(ICaptureHost host) => _host = host;

    public bool IsCapturing => Volatile.Read(ref _capturing) == 1;
    public bool IsForwardingTrackpad => IsCapturing && _trackpad;
    public CaptureExitReason LastExitReason { get; private set; }

    public bool Start(bool trackpad)
    {
        if (Interlocked.CompareExchange(ref _capturing, 1, 0) != 0)
            return false;

        try
        {
            _trackpad = trackpad;
            _host.BeginForwarding(trackpad);
            // If clipping fails, forwarding still works; the cursor just roams.
            if (trackpad)
                _host.ClipCursor();
        }
        catch
        {
            Stop(CaptureExitReason.UnhandledException);
            throw;
        }

        Safe(() => _host.CaptureChanged(true, CaptureExitReason.None));
        return true;
    }

    // Returns true if this call ended an active capture.
    public bool Stop(CaptureExitReason reason)
    {
        var wasCapturing = Interlocked.Exchange(ref _capturing, 0) == 1;

        // Always free the cursor first, even if capture already looked stopped.
        Safe(_host.ReleaseCursor);
        if (!wasCapturing)
            return false;

        LastExitReason = reason;
        Safe(_host.EndForwarding);
        Safe(_host.SendReleaseReports);
        Safe(() => _host.CaptureChanged(false, reason));
        return true;
    }

    static void Safe(Action action)
    {
        try
        {
            action();
        }
        catch
        {
            // An exit path must never be interrupted part way through.
        }
    }
}

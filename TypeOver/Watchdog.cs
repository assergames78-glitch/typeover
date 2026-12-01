namespace TypeOver;

// Watches a heartbeat from the UI thread on a background thread. If the UI
// thread stops beating for longer than the timeout while capture is active,
// the hang action runs on the watchdog thread (it frees the cursor with
// ClipCursor(NULL), which works from any thread).
sealed class Watchdog : IDisposable
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(2);

    readonly Func<bool> _isActive;
    readonly Action _onHang;
    readonly long _timeoutMs;
    long _lastBeat;
    volatile bool _disposed;

    public Watchdog(Func<bool> isActive, Action onHang, TimeSpan timeout, long now)
    {
        _isActive = isActive;
        _onHang = onHang;
        _timeoutMs = (long)timeout.TotalMilliseconds;
        _lastBeat = now;
    }

    public void Beat(long now) => Interlocked.Exchange(ref _lastBeat, now);

    // Returns true if the hang action ran.
    public bool Check(long now)
    {
        if (!_isActive() || now - Interlocked.Read(ref _lastBeat) <= _timeoutMs)
            return false;
        _onHang();
        return true;
    }

    public void StartThread(TimeSpan pollInterval)
    {
        var thread = new Thread(() =>
        {
            while (!_disposed)
            {
                Thread.Sleep(pollInterval);
                try
                {
                    Check(Environment.TickCount64);
                }
                catch
                {
                    // Keep watching.
                }
            }
        })
        {
            IsBackground = true,
            Name = "TypeOver capture watchdog"
        };
        thread.Start();
    }

    public void Dispose() => _disposed = true;
}

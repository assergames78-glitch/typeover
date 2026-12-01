namespace TypeOver;

// Sends mouse reports on their own path, independent of the keyboard's lock.
// Movement, wheel and pan are accumulated and flushed on a steady timer;
// button changes are sent immediately. Reports are never queued: each send
// carries everything accumulated since the last one. Thread-safe.
sealed class MouseSender : IMouseSink, IDisposable
{
    public static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(10);
    static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(1);

    readonly object _gate = new();
    readonly MouseAccumulator _accumulator = new();
    readonly Func<byte[], Task> _send;
    readonly SemaphoreSlim _sendLock = new(1, 1);
    CancellationTokenSource? _timer;
    bool _active;

    public MouseSender(Func<byte[], Task> send) => _send = send;

    public event Action<Exception>? SendFailed;

    public bool IsActive
    {
        get { lock (_gate) return _active; }
    }

    public void Configure(double pointerSpeed, double scrollSpeed, bool invertScroll)
    {
        lock (_gate)
        {
            _accumulator.PointerSpeed = pointerSpeed;
            _accumulator.ScrollSpeed = scrollSpeed;
            _accumulator.InvertScroll = invertScroll;
        }
    }

    // Starts accepting input and flushing it. With runTimer false the caller
    // drives flushing through TickAsync (used by tests).
    public void Start(bool runTimer = true)
    {
        CancellationTokenSource? timer = null;
        lock (_gate)
        {
            if (_active)
                return;
            _accumulator.Reset();
            _active = true;
            if (runTimer)
                _timer = timer = new CancellationTokenSource();
        }
        if (timer is not null)
            _ = RunTimerAsync(timer.Token);
    }

    // Stops accepting input and forgets anything not yet sent. Safe from any thread.
    public void Stop()
    {
        CancellationTokenSource? timer;
        lock (_gate)
        {
            _active = false;
            _accumulator.Reset();
            timer = _timer;
            _timer = null;
        }
        timer?.Cancel();
        timer?.Dispose();
    }

    public void Move(int dx, int dy)
    {
        lock (_gate)
            if (_active)
                _accumulator.AddMotion(dx, dy);
    }

    public void Wheel(int delta)
    {
        lock (_gate)
            if (_active)
                _accumulator.AddWheel(delta);
    }

    public void Pan(int delta)
    {
        lock (_gate)
            if (_active)
                _accumulator.AddPan(delta);
    }

    // FlushAsync never throws, so the button send can run unobserved.
    void IMouseSink.Button(MouseButtons button, bool down) => _ = ButtonAsync(button, down);

    public Task ButtonAsync(MouseButtons button, bool down)
    {
        lock (_gate)
        {
            if (!_active || !_accumulator.SetButton(button, down))
                return Task.CompletedTask;
        }
        return FlushAsync(urgent: true);
    }

    // One flush-timer tick. If a send is still in flight the tick is skipped,
    // and movement that misses two ticks in a row is dropped.
    public Task TickAsync() => FlushAsync(urgent: false);

    // Forgets held buttons and pending movement and sends an all-zero report.
    // Safe from any thread; waits for an in-flight send so the zeros go last.
    public async Task<bool> SendReleaseAsync()
    {
        lock (_gate)
            _accumulator.Reset();

        if (!await _sendLock.WaitAsync(ReleaseTimeout).ConfigureAwait(false))
            return false;
        try
        {
            await _send(new byte[HidReportMap.MouseInputLength]).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            SendFailed?.Invoke(ex);
            return false;
        }
        finally
        {
            _sendLock.Release();
        }
    }

    async Task FlushAsync(bool urgent)
    {
        if (urgent)
        {
            await _sendLock.WaitAsync().ConfigureAwait(false);
        }
        else if (!_sendLock.Wait(0))
        {
            lock (_gate)
                _accumulator.TickBlocked();
            return;
        }

        try
        {
            byte[]? report;
            lock (_gate)
                report = _active ? _accumulator.TakeReport() : null;
            if (report is not null)
                await _send(report).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            SendFailed?.Invoke(ex);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    async Task RunTimerAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var timer = new PeriodicTimer(FlushInterval);
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                // Not awaited: a slow send must make the next tick see the link
                // as busy rather than delay it.
                _ = TickAsync();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // The send lock is left undisposed: a release report may still be in flight.
    public void Dispose() => Stop();
}

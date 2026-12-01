namespace TypeOver;

// Forwards laptop touchpad frames to the iPad as trackpad reports. Reports are
// sent as fast as the link allows without building a backlog: a report that
// only moves contacts replaces an unsent one that also only moved contacts,
// while touch-down and lift reports are always delivered in order. Thread-safe.
sealed class TouchpadSender(TouchpadSource source, Func<byte[], Task> send)
{
    const int MaxQueued = 6;
    static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(1);

    readonly object _gate = new();
    readonly TouchpadFrameAssembler _assembler = new();
    readonly TouchpadReportBuilder _builder = new(source);
    readonly List<(byte[] Report, bool Transition)> _queue = [];
    readonly SemaphoreSlim _sendLock = new(1, 1);
    bool _active;
    bool _draining;
    int _lastScanTime;

    public event Action<Exception>? SendFailed;

    public bool IsActive
    {
        get { lock (_gate) return _active; }
    }

    public void Configure(bool flipX, bool flipY)
    {
        lock (_gate)
        {
            _builder.FlipX = flipX;
            _builder.FlipY = flipY;
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            _assembler.Reset();
            _builder.Reset();
            _queue.Clear();
            _active = true;
        }
    }

    // Stops forwarding and forgets unsent reports. Safe from any thread.
    public void Stop()
    {
        lock (_gate)
        {
            _active = false;
            _queue.Clear();
        }
    }

    public void OnInput(TouchpadInput input)
    {
        bool startDrain;
        lock (_gate)
        {
            if (!_active || _assembler.Add(input) is not { } frame)
                return;
            _lastScanTime = frame.ScanTime;
            var (report, transition) = _builder.Build(frame);

            if (_queue.Count > 0 && !_queue[^1].Transition && !transition)
                _queue[^1] = (report, false);
            else
                _queue.Add((report, transition));

            // The link is badly behind: drop pure movement, keep transitions.
            if (_queue.Count > MaxQueued)
                _queue.RemoveAll(item => !item.Transition);

            startDrain = !_draining;
            _draining = true;
        }
        if (startDrain)
            _ = DrainAsync();
    }

    // Lifts every contact and sends an all-zero report. Safe from any thread.
    public async Task<bool> SendReleaseAsync()
    {
        List<byte[]> reports;
        lock (_gate)
        {
            _queue.Clear();
            _assembler.Reset();
            reports = _builder.BuildRelease(_lastScanTime);
        }

        if (!await _sendLock.WaitAsync(ReleaseTimeout).ConfigureAwait(false))
            return false;
        try
        {
            foreach (var report in reports)
                await send(report).ConfigureAwait(false);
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

    // Exposed for tests: completes when the queue has been sent.
    public Task DrainAsync() => DrainCoreAsync();

    async Task DrainCoreAsync()
    {
        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            while (true)
            {
                byte[] report;
                lock (_gate)
                {
                    if (_queue.Count == 0 || !_active)
                    {
                        _queue.Clear();
                        _draining = false;
                        return;
                    }
                    report = _queue[0].Report;
                    _queue.RemoveAt(0);
                }

                try
                {
                    await send(report).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    SendFailed?.Invoke(ex);
                }
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }
}

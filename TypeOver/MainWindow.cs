using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace TypeOver;

enum PointerMode
{
    None,
    Mouse,
    Touchpad
}

sealed class MainWindow : Window, ICaptureHost
{
    const string ReadyTrackpadText = "Press Enter to control iPad (keyboard + trackpad).";
    const string ReadyKeyboardText = "Press Enter to type to iPad.";
    const string ControllingText = "Controlling iPad. Press Esc or Ctrl+Shift+F12 to stop.";
    const string TypingText = "Typing to iPad. Press Esc or Ctrl+Shift+F12 to stop.";
    const int StopHotkeyId = 0x7470;
    static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMilliseconds(250);
    static readonly uint RawInputHeaderSize = (uint)Marshal.SizeOf<NativeMethods.RAWINPUTHEADER>();

    readonly BleKeyboard _keyboard = new();
    readonly PressedKeys _pressedKeys = new();
    readonly MouseSender _mouse;
    readonly RawMouseTranslator _translator;
    readonly LaptopTouchpad? _laptopTouchpad;
    readonly TouchpadSender? _touchpad;
    volatile PointerMode _pointerMode;
    readonly CaptureController _capture;
    readonly Watchdog _watchdog;
    readonly DispatcherTimer _heartbeat;
    readonly DispatcherTimer _saveTimer;
    readonly SettingsStore _settingsStore = new(SettingsStore.DefaultPath);
    Settings _settings;

    readonly ContentControl _main = new();
    readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Margin = new(24) };
    readonly Button _button = new() { Margin = new(24) };
    readonly GroupBox _settingsPanel;
    readonly CheckBox _commandBox = new() { Content = "Ctrl key sends Command ⌘ (Windows key sends Control)", Focusable = false, Margin = new(0, 4, 0, 4) };
    readonly CheckBox _trackpadBox = new() { Content = "Forward trackpad to iPad", Focusable = false, Margin = new(0, 4, 0, 4) };
    readonly CheckBox _invertBox = new() { Content = "Invert scroll", Focusable = false, Margin = new(0, 4, 0, 4) };
    readonly CheckBox _gesturesBox = new() { Content = "Act as a real trackpad (iPad gestures, smooth scrolling)", Focusable = false, Margin = new(0, 4, 0, 4) };
    readonly CheckBox _tapDragBox = new() { Content = "Double-tap and hold to drag", Focusable = false, Margin = new(0, 4, 0, 4) };
    readonly CheckBox _flipXBox = new() { Content = "Reverse left/right", Focusable = false, Margin = new(0, 4, 24, 4) };
    readonly CheckBox _flipYBox = new() { Content = "Reverse up/down", Focusable = false, Margin = new(0, 4, 0, 4) };
    readonly StackPanel _trackpadSettings = new();
    readonly StackPanel _mouseSettings = new();
    readonly TextBlock _gesturesHint = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 4) };
    readonly Slider _pointerSlider = SpeedSlider();
    readonly Slider _scrollSlider = SpeedSlider();
    readonly TextBlock _pointerLabel = new() { Width = 170, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _scrollLabel = new() { Width = 170, VerticalAlignment = VerticalAlignment.Center };

    HwndSource? _source;
    byte[] _rawBuffer = new byte[64];
    NativeMethods.RECT? _clip;
    bool _hotkeyRegistered;
    bool _hidReady;
    bool _resetting;
    bool _mouseWasSubscribed;
    bool _touchpadWasSubscribed;
    string? _notice;
    Task _releaseTask = Task.CompletedTask;
    CancellationTokenSource? _pasteCancellation;

    public MainWindow()
    {
        Title = "TypeOver";
        Width = 600;
        Height = 640;
        FontSize = 20;

        _settings = _settingsStore.Load();
        _mouse = new MouseSender(_keyboard.SendMouseAsync);
        _translator = new RawMouseTranslator(_mouse);
        try
        {
            _laptopTouchpad = LaptopTouchpad.Find();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or ExternalException)
        {
            _laptopTouchpad = null;
        }
        if (_laptopTouchpad is not null)
            _touchpad = new TouchpadSender(_laptopTouchpad.Source, _keyboard.SendTouchpadAsync);
        // The trackpad's physical size goes into the report map, so the iPad
        // scales finger movement like a trackpad of the laptop's real size.
        var reportMap = HidReportMap.Build(_laptopTouchpad?.Source.Geometry ?? TouchpadGeometry.Default);
        _capture = new CaptureController(this);
        _settingsPanel = BuildSettingsPanel();
        ApplySettings();

        var root = new DockPanel();
        DockPanel.SetDock(_settingsPanel, Dock.Bottom);
        root.Children.Add(_settingsPanel);
        root.Children.Add(_main);
        Content = root;
        ShowMessage("Starting Bluetooth...");

        _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _settingsStore.Save(_settings);
        };

        // Failsafe: a background thread frees the cursor if the UI thread hangs.
        _watchdog = new Watchdog(() => _capture.IsCapturing,
            () => _capture.Stop(CaptureExitReason.Watchdog),
            Watchdog.DefaultTimeout, Environment.TickCount64);
        _watchdog.StartThread(HeartbeatInterval);
        _heartbeat = new DispatcherTimer(DispatcherPriority.Normal) { Interval = HeartbeatInterval };
        _heartbeat.Tick += (_, _) => OnHeartbeat();
        _heartbeat.Start();

        Loaded += async (_, _) =>
        {
            try
            {
                await _keyboard.StartAsync(reportMap);
            }
            catch (Exception ex)
            {
                ShowMessage($"Bluetooth could not start: {ex.Message}");
            }
        };
        // Alt+Tab, clicking away, Ctrl+Alt+Del and the lock screen all deactivate
        // the window. Capture only resumes when the user presses Enter again.
        Deactivated += (_, _) => StopCapture(CaptureExitReason.Deactivated);
        Closed += (_, _) =>
        {
            StopCapture(CaptureExitReason.WindowClosed);
            _heartbeat.Stop();
            _watchdog.Dispose();
            if (_saveTimer.IsEnabled)
                _settingsStore.Save(_settings);
            _releaseTask.Wait(TimeSpan.FromMilliseconds(500));
            _mouse.Dispose();
            _laptopTouchpad?.Dispose();
            _keyboard.Dispose();
        };
        _keyboard.ConnectionChanged += () => Dispatcher.BeginInvoke(OnConnectionChanged);
        _keyboard.StatusChanged += message => Dispatcher.BeginInvoke(() =>
        {
            if (!_keyboard.HasSubscriber)
                ShowMessage(message);
            else
                _button.Content = message;
        });

        _button.Click += (_, _) =>
        {
            // While the trackpad is forwarded every click belongs to the iPad,
            // even if the laptop cursor happens to be over this button.
            if (_capture.IsForwardingTrackpad)
                return;
            if (_capture.IsCapturing || _pasteCancellation is not null)
                StopCapture(CaptureExitReason.UserClick);
            // Only Enter starts capture: a click that merely refocuses the
            // window must not grab the cursor again.
            else if (InputManager.Current.MostRecentInputDevice is KeyboardDevice)
                StartCapture();
        };
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Paste,
            async (_, e) =>
            {
                e.Handled = true;
                await PasteClipboardAsync();
            },
            (_, e) =>
            {
                e.CanExecute = _keyboard.HasSubscriber && _hidReady && _pasteCancellation is null;
                e.Handled = true;
            }));
        _button.PreviewKeyDown += OnKeyDown;
        _button.PreviewKeyUp += OnKeyUp;

        // While the trackpad is forwarded, clicks and scrolls inside the window
        // belong to the iPad, not to TypeOver's own controls.
        PreviewMouseDown += SwallowWhileForwarding;
        PreviewMouseUp += SwallowWhileForwarding;
        PreviewMouseWheel += SwallowWhileForwarding;
    }

    // Used by Program for unhandled exceptions; safe from any thread.
    public void EmergencyStop(CaptureExitReason reason, TimeSpan waitForRelease)
    {
        NativeMethods.ReleaseCursorClip();
        _capture.Stop(reason);
        _releaseTask.Wait(waitForRelease);
    }

    public void ShowError(Exception exception)
    {
        if (_keyboard.HasSubscriber && _hidReady)
            _button.Content = $"Error: {exception.Message} {ReadyText}";
        else
            ShowMessage($"Error: {exception.Message}");
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _source = (HwndSource)PresentationSource.FromVisual(this);
        _source.AddHook(WndProc);

        // Generic Desktop / Mouse: relative pointer input, including what Windows
        // synthesises from the touchpad (mouse mode). Digitizer / Touch Pad: the
        // touchpad's raw finger contacts (trackpad mode). Both are delivered only
        // while the window is in the foreground.
        var devices = new[]
        {
            new NativeMethods.RAWINPUTDEVICE { UsagePage = 0x01, Usage = 0x02, Flags = 0, Target = _source.Handle },
            new NativeMethods.RAWINPUTDEVICE { UsagePage = LaptopTouchpad.UsagePage, Usage = LaptopTouchpad.Usage, Flags = 0, Target = _source.Handle }
        };
        var deviceCount = _laptopTouchpad is null ? 1u : 2u;
        if (!NativeMethods.RegisterRawInputDevices(devices, deviceCount, (uint)Marshal.SizeOf<NativeMethods.RAWINPUTDEVICE>()))
            _notice = "Trackpad input is unavailable (raw input registration failed).";
    }

    // The key that pastes the Windows clipboard. With Ctrl as Command, Ctrl+V
    // is the iPad's own paste (Command+V) while controlling it.
    string PasteKeys => _settings.CtrlAsCommand ? "Ctrl+Shift+V" : "Ctrl+V";
    string ReadyText => $"{(_settings.TrackpadEnabled ? ReadyTrackpadText : ReadyKeyboardText)} Press {PasteKeys} to paste.";
    string CapturingText => _capture.IsForwardingTrackpad
        ? $"{ControllingText} {PasteKeys} pastes your PC clipboard."
        : TypingText.Replace("Press Esc", $"Press {PasteKeys} to paste. Press Esc");
    string Instructions => _capture.IsCapturing ? CapturingText : ReadyText;

    void ShowMessage(string text)
    {
        _message.Text = text;
        _main.Content = _message;
    }

    void ShowButton(string text)
    {
        _button.Content = text;
        _main.Content = _button;
        // Focus only succeeds once the newly shown button has been laid out.
        UpdateLayout();
        _button.Focus();
    }

    string WithNotice(string text) => _notice is null ? text : $"{_notice}\n\n{text}";

    async void OnConnectionChanged()
    {
        if (!_keyboard.HasSubscriber)
        {
            _hidReady = false;
            _mouseWasSubscribed = false;
            _touchpadWasSubscribed = false;
            StopCapture(CaptureExitReason.Disconnected);
            ShowMessage("iPad disconnected. Pair from your iPad or reconnect it.");
            return;
        }

        if (_hidReady)
        {
            // Pointer reports may be subscribed after the keyboard one.
            if (_keyboard.HasMouseSubscriber && !_mouseWasSubscribed)
            {
                _mouseWasSubscribed = true;
                await _mouse.SendReleaseAsync();
            }
            if (_keyboard.HasTouchpadSubscriber && !_touchpadWasSubscribed)
            {
                _touchpadWasSubscribed = true;
                try
                {
                    await _keyboard.SendTouchpadAsync(new byte[HidReportMap.TouchpadInputLength]);
                }
                catch (Exception)
                {
                }
            }
            return;
        }
        if (_resetting)
            return;

        // On every (re)connection, release all keys and buttons before
        // anything else can be sent.
        _resetting = true;
        try
        {
            _mouseWasSubscribed = _keyboard.HasMouseSubscriber;
            _touchpadWasSubscribed = _keyboard.HasTouchpadSubscriber;
            await _keyboard.SendReleaseReportsAsync();
            _hidReady = true;
        }
        catch (Exception ex)
        {
            ShowMessage($"Could not reset the iPad's keyboard state: {ex.Message}");
        }
        finally
        {
            _resetting = false;
        }

        if (_hidReady && _keyboard.HasSubscriber && !_capture.IsCapturing && _pasteCancellation is null)
            ShowButton(WithNotice(ReadyText));
        else if (!_keyboard.HasSubscriber)
            OnConnectionChanged();
    }

    void StartCapture()
    {
        if (_pasteCancellation is not null || !_keyboard.HasSubscriber || !_hidReady)
            return;

        var useTouchpad = _settings.TrackpadGestures && _touchpad is not null && _keyboard.HasTouchpadSubscriber;
        _pointerMode = !_settings.TrackpadEnabled ? PointerMode.None
            : useTouchpad ? PointerMode.Touchpad
            : _keyboard.HasMouseSubscriber ? PointerMode.Mouse
            : PointerMode.None;
        var trackpad = _pointerMode != PointerMode.None;
        _notice = !_settings.TrackpadEnabled ? null
            : !trackpad ? "The iPad hasn't enabled the trackpad. Forget this PC in the iPad's Bluetooth settings and pair again."
            : _settings.TrackpadGestures && _touchpad is null ? "No precision touchpad found, so the trackpad is sent as a mouse."
            : _settings.TrackpadGestures && !_keyboard.HasTouchpadSubscriber ? "The iPad hasn't enabled trackpad gestures (it needs iPadOS 14.5 or later, and pairing again after updating TypeOver), so the trackpad is sent as a mouse."
            : null;
        _pressedKeys.Clear();
        if (_capture.Start(trackpad))
        {
            SetControlsInteractive(!trackpad);
            ShowButton(WithNotice(CapturingText));
        }
    }

    // Every exit path ends here (or in CaptureController.Stop from the watchdog).
    void StopCapture(CaptureExitReason reason)
    {
        _pasteCancellation?.Cancel();
        _capture.Stop(reason);
        _pressedKeys.Clear();
        SetControlsInteractive(true);
        _button.Content = _pasteCancellation is null
            ? ReadyText
            : "Cancelling paste. Please wait.";
    }

    void OnHeartbeat()
    {
        _watchdog.Beat(Environment.TickCount64);

        // Windows drops the clip on Ctrl+Alt+Del, UAC prompts and similar.
        // If that happens while capturing, stop rather than re-clip.
        if (_capture.IsForwardingTrackpad && _clip is { } expected &&
            NativeMethods.GetClipCursor(out var actual) && !SameRect(expected, actual))
        {
            StopCapture(CaptureExitReason.CursorClipLost);
        }
    }

    static bool SameRect(NativeMethods.RECT a, NativeMethods.RECT b) =>
        a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom;

    // During trackpad capture the window's content can't be hit at all, so the
    // laptop cursor resting on the button or settings can never click them.
    // The button keeps keyboard focus, so Esc and typing still work.
    void SetControlsInteractive(bool interactive)
    {
        _main.IsHitTestVisible = interactive;
        _settingsPanel.IsHitTestVisible = interactive;
        _settingsPanel.IsEnabled = interactive && !_capture.IsCapturing;
    }

    void SwallowWhileForwarding(object sender, RoutedEventArgs e)
    {
        if (_capture.IsForwardingTrackpad)
            e.Handled = true;
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case NativeMethods.WM_INPUT:
                // Not marked handled: DefWindowProc must clean up the input.
                if (_capture.IsForwardingTrackpad)
                    ReadRawInput(lParam);
                break;

            case NativeMethods.WM_MOUSEWHEEL or NativeMethods.WM_MOUSEHWHEEL:
                // Precision touchpad two-finger scrolling arrives only as these
                // messages. In trackpad mode the iPad scrolls from the fingers.
                if (_capture.IsForwardingTrackpad && _pointerMode == PointerMode.Mouse)
                {
                    var delta = (short)((wParam.ToInt64() >> 16) & 0xffff);
                    _translator.OnWheelMessage(msg == NativeMethods.WM_MOUSEHWHEEL, delta, Environment.TickCount64);
                    handled = true;
                }
                break;

            case NativeMethods.WM_HOTKEY when wParam.ToInt32() == StopHotkeyId:
                StopCapture(CaptureExitReason.Hotkey);
                handled = true;
                break;
        }
        return IntPtr.Zero;
    }

    void ReadRawInput(IntPtr handle)
    {
        uint size = 0;
        NativeMethods.GetRawInputData(handle, NativeMethods.RID_INPUT, null, ref size, RawInputHeaderSize);
        if (size == 0)
            return;
        if (size > _rawBuffer.Length)
            _rawBuffer = new byte[size];
        if (NativeMethods.GetRawInputData(handle, NativeMethods.RID_INPUT, _rawBuffer, ref size, RawInputHeaderSize) != size)
            return;
        var data = _rawBuffer.AsSpan(0, (int)size);
        var type = BitConverter.ToUInt32(_rawBuffer, 0);
        if (_pointerMode == PointerMode.Mouse && type == NativeMethods.RIM_TYPEMOUSE)
        {
            if (RawMouse.Parse(data, (int)RawInputHeaderSize) is { } input)
                _translator.OnRawInput(input, Environment.TickCount64);
        }
        else if (_pointerMode == PointerMode.Touchpad && type == Hid.RIM_TYPEHID &&
                 _laptopTouchpad is not null && _touchpad is not null &&
                 RawInputDevice(_rawBuffer) == _laptopTouchpad.Device)
        {
            foreach (var input in _laptopTouchpad.Parse(data[(int)RawInputHeaderSize..]))
                _touchpad.OnInput(input);
        }
    }

    // RAWINPUTHEADER.hDevice follows dwType and dwSize.
    static IntPtr RawInputDevice(byte[] buffer) =>
        IntPtr.Size == 8 ? (IntPtr)BitConverter.ToInt64(buffer, 8) : BitConverter.ToInt32(buffer, 8);

    void ICaptureHost.BeginForwarding(bool trackpad)
    {
        if (trackpad && _pointerMode == PointerMode.Touchpad)
        {
            _touchpad!.Start();
        }
        else if (trackpad)
        {
            _translator.Reset(SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            _mouse.Start();
        }
        if (_source is not null)
        {
            _hotkeyRegistered = NativeMethods.RegisterHotKey(_source.Handle, StopHotkeyId,
                NativeMethods.MOD_CONTROL | NativeMethods.MOD_SHIFT | NativeMethods.MOD_NOREPEAT,
                NativeMethods.VK_F12);
            if (!_hotkeyRegistered)
                _notice = "Ctrl+Shift+F12 is in use by another app. Use Esc or switch away to stop.";
        }
    }

    bool ICaptureHost.ClipCursor()
    {
        _clip = null;
        if (_source is null || CursorClip.ForWindow(_source.Handle) is not { } bounds)
            return false;
        _clip = NativeMethods.ClipCursorTo(bounds);
        return _clip is not null;
    }

    void ICaptureHost.ReleaseCursor() => NativeMethods.ReleaseCursorClip();

    void ICaptureHost.EndForwarding()
    {
        _mouse.Stop();
        _touchpad?.Stop();
    }

    // May run on the watchdog thread: touches only thread-safe objects.
    void ICaptureHost.SendReleaseReports()
    {
        if (!_keyboard.HasSubscriber)
            return;
        _releaseTask = Task.Run(async () =>
        {
            try
            {
                if (_keyboard.HasMouseSubscriber)
                    await _mouse.SendReleaseAsync();
            }
            catch
            {
            }
            try
            {
                // Lifts any finger still on the iPad's trackpad.
                if (_touchpad is not null && _keyboard.HasTouchpadSubscriber)
                    await _touchpad.SendReleaseAsync();
            }
            catch
            {
            }
            try
            {
                await _keyboard.SendAsync(new byte[HidReportMap.KeyboardInputLength]);
            }
            catch
            {
            }
        });
    }

    void ICaptureHost.CaptureChanged(bool capturing, CaptureExitReason reason)
    {
        if (capturing)
            return;
        Dispatcher.BeginInvoke(() =>
        {
            // Capture may already have restarted since this stop was queued.
            if (_capture.IsCapturing)
                return;
            _clip = null;
            if (_hotkeyRegistered && _source is not null)
                NativeMethods.UnregisterHotKey(_source.Handle, StopHotkeyId);
            _hotkeyRegistered = false;
            _pressedKeys.Clear();
            SetControlsInteractive(true);
            // An unhandled-exception stop keeps the error text ShowError displayed.
            if (_keyboard.HasSubscriber && _hidReady && _pasteCancellation is null &&
                reason != CaptureExitReason.UnhandledException)
                _button.Content = reason switch
                {
                    CaptureExitReason.Watchdog => $"Stopped because TypeOver stopped responding. {ReadyText}",
                    CaptureExitReason.CursorClipLost => $"Stopped because Windows released the cursor. {ReadyText}",
                    _ => ReadyText
                };
        });
    }

    void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = RealKey(e);
        if (key == Key.Escape && (_capture.IsCapturing || _pasteCancellation is not null))
        {
            e.Handled = true;
            StopCapture(CaptureExitReason.Escape);
            return;
        }

        if (_pasteCancellation is not null)
        {
            e.Handled = true;
            return;
        }

        // Ctrl+Shift+V pastes the Windows clipboard in every mode.
        if (_settings.CtrlAsCommand && key == Key.V &&
            Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            e.Handled = true;
            if (_keyboard.HasSubscriber && _hidReady)
                _ = PasteClipboardAsync();
            return;
        }

        // Not controlling: Ctrl+V (the Paste command) also pastes.
        if (!_capture.IsCapturing)
            return;

        // Classic layout: Ctrl+V is reserved for pasting the Windows clipboard.
        // Ctrl-as-Command layout: it is forwarded, becoming Command+V on the iPad.
        if (!_settings.CtrlAsCommand)
            foreach (InputGesture gesture in ApplicationCommands.Paste.InputGestures)
                if (gesture.Matches(_button, e))
                    return;

        e.Handled = true;
        if (e.IsRepeat)
            return;

        _pressedKeys.Press(key);
        _keyboard.Send(_pressedKeys.ToBytes());
    }

    void OnKeyUp(object sender, KeyEventArgs e)
    {
        if (_pasteCancellation is not null)
        {
            e.Handled = true;
            return;
        }
        if (!_capture.IsCapturing)
            return;

        e.Handled = true;
        _pressedKeys.Release(RealKey(e));
        _keyboard.Send(_pressedKeys.ToBytes());
    }

    async Task PasteClipboardAsync()
    {
        if (_pasteCancellation is not null || !_keyboard.HasSubscriber)
            return;

        using var cancellation = new CancellationTokenSource();
        _pasteCancellation = cancellation;
        _pressedKeys.Clear();
        CommandManager.InvalidateRequerySuggested();
        string? error = null;
        try
        {
            var text = Clipboard.GetText();
            if (text.Length == 0)
            {
                error = "Clipboard has no text.";
            }
            else if (!ClipboardText.CanType(text, out var unsupported))
            {
                error = $"Cannot paste: unsupported character U+{unsupported.Value:X4}. No clipboard text was sent.";
            }
            else
            {
                _button.Content = "Pasting to iPad. Click or press Esc to cancel.";
                await _keyboard.SendAsync(_pressedKeys.ToBytes());
                cancellation.Token.ThrowIfCancellationRequested();
                await ClipboardText.TypeAsync(text, _keyboard.SendAsync, cancellation.Token);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            error = $"Paste failed: {ex.Message}";
        }
        finally
        {
            _pasteCancellation = null;
            CommandManager.InvalidateRequerySuggested();
            if (_keyboard.HasSubscriber)
            {
                var instructions = Instructions;
                _button.Content = error is null || cancellation.IsCancellationRequested
                    ? instructions
                    : $"{error} {instructions}";
            }
        }
    }

    GroupBox BuildSettingsPanel()
    {
        _commandBox.IsChecked = _settings.CtrlAsCommand;
        _trackpadBox.IsChecked = _settings.TrackpadEnabled;
        _gesturesBox.IsChecked = _settings.TrackpadGestures;
        _tapDragBox.IsChecked = _settings.TapToDrag;
        _flipXBox.IsChecked = _settings.ReverseTrackpadX;
        _flipYBox.IsChecked = _settings.ReverseTrackpadY;
        _invertBox.IsChecked = _settings.InvertScroll;
        _pointerSlider.Value = _settings.PointerSpeed;
        _scrollSlider.Value = _settings.ScrollSpeed;

        _commandBox.Click += (_, _) => UpdateSettings(_settings with { CtrlAsCommand = _commandBox.IsChecked == true });
        _trackpadBox.Click += (_, _) => UpdateSettings(_settings with { TrackpadEnabled = _trackpadBox.IsChecked == true });
        _invertBox.Click += (_, _) => UpdateSettings(_settings with { InvertScroll = _invertBox.IsChecked == true });
        _gesturesBox.Click += (_, _) => UpdateSettings(_settings with { TrackpadGestures = _gesturesBox.IsChecked == true });
        _tapDragBox.Click += (_, _) => UpdateSettings(_settings with { TapToDrag = _tapDragBox.IsChecked == true });
        _flipXBox.Click += (_, _) => UpdateSettings(_settings with { ReverseTrackpadX = _flipXBox.IsChecked == true });
        _flipYBox.Click += (_, _) => UpdateSettings(_settings with { ReverseTrackpadY = _flipYBox.IsChecked == true });
        _pointerSlider.ValueChanged += (_, e) => UpdateSettings(_settings with { PointerSpeed = e.NewValue });
        _scrollSlider.ValueChanged += (_, e) => UpdateSettings(_settings with { ScrollSpeed = e.NewValue });

        var windowsSettings = new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run("Open Windows touchpad settings"))
        {
            Focusable = false
        };
        windowsSettings.Click += (_, _) =>
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:devices-touchpad") { UseShellExecute = true });
            }
            catch (Exception)
            {
            }
            _button.Focus();
        };
        if (_laptopTouchpad is not null)
            _gesturesHint.Inlines.Add(
                $"Laptop touchpad: {_laptopTouchpad.Source.Geometry.WidthMm:0} x {_laptopTouchpad.Source.Geometry.HeightMm:0} mm. ");
        _gesturesHint.Inlines.Add(
            "Tracking speed, scroll direction and tap to click are set on the iPad in Settings > General > Trackpad. " +
            "Windows uses three- and four-finger swipes itself and stops control when they switch apps; to use them on the iPad, " +
            "set them to \"Nothing\" in Windows. ");
        _gesturesHint.Inlines.Add(windowsSettings);

        _mouseSettings.Children.Add(SliderRow(_pointerLabel, _pointerSlider));
        _mouseSettings.Children.Add(SliderRow(_scrollLabel, _scrollSlider));
        _mouseSettings.Children.Add(_invertBox);

        var panel = new StackPanel();
        panel.Children.Add(_commandBox);
        panel.Children.Add(_trackpadBox);
        if (_laptopTouchpad is not null)
        {
            panel.Children.Add(_gesturesBox);
            var flips = new StackPanel { Orientation = Orientation.Horizontal };
            flips.Children.Add(_flipXBox);
            flips.Children.Add(_flipYBox);
            _trackpadSettings.Children.Add(_tapDragBox);
            _trackpadSettings.Children.Add(flips);
            _trackpadSettings.Children.Add(_gesturesHint);
            panel.Children.Add(_trackpadSettings);
        }
        panel.Children.Add(_mouseSettings);
        return new GroupBox
        {
            Header = "Settings",
            FontSize = 14,
            Margin = new(24, 0, 24, 16),
            Padding = new(8),
            Content = panel
        };
    }

    void UpdateSettings(Settings settings)
    {
        _settings = settings.Normalized();
        ApplySettings();
        _saveTimer.Stop();
        _saveTimer.Start();
        if (_keyboard.HasSubscriber && _hidReady && !_capture.IsCapturing && _pasteCancellation is null)
            _button.Content = ReadyText;
        _button.Focus();
    }

    void ApplySettings()
    {
        _mouse.Configure(_settings.PointerSpeed, _settings.ScrollSpeed, _settings.InvertScroll);
        _pointerLabel.Text = $"Pointer speed: {_settings.PointerSpeed:0.00}x";
        _scrollLabel.Text = $"Scroll speed: {_settings.ScrollSpeed:0.00}x";
        // Settings can only change while not capturing, so no key is held here.
        _pressedKeys.CtrlAsCommand = _settings.CtrlAsCommand;
        _pressedKeys.Clear();
        // Speed and scrolling sliders only apply when the trackpad is sent as a mouse.
        var gestures = _settings.TrackpadGestures && _laptopTouchpad is not null;
        _gesturesBox.IsEnabled = _settings.TrackpadEnabled;
        _touchpad?.Configure(_settings.ReverseTrackpadX, _settings.ReverseTrackpadY, _settings.TapToDrag);
        _trackpadSettings.Visibility = gestures && _settings.TrackpadEnabled ? Visibility.Visible : Visibility.Collapsed;
        _mouseSettings.Visibility = gestures || !_settings.TrackpadEnabled ? Visibility.Collapsed : Visibility.Visible;
    }

    static Slider SpeedSlider() => new()
    {
        Minimum = Settings.MinSpeed,
        Maximum = Settings.MaxSpeed,
        SmallChange = 0.05,
        LargeChange = 0.25,
        TickFrequency = 0.05,
        IsSnapToTickEnabled = true,
        Focusable = false,
        Width = 300,
        VerticalAlignment = VerticalAlignment.Center
    };

    static StackPanel SliderRow(TextBlock label, Slider slider)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(0, 4, 0, 4) };
        row.Children.Add(label);
        row.Children.Add(slider);
        return row;
    }

    // WPF reports Alt and Alt-combinations as Key.System, hiding the actual key.
    static Key RealKey(KeyEventArgs e) => e.Key == Key.System ? e.SystemKey : e.Key;
}

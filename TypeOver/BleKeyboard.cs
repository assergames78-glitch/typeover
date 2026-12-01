using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using static Windows.Devices.Bluetooth.GenericAttributeProfile.GattCharacteristicProperties;

namespace TypeOver;

sealed class BleKeyboard : IDisposable
{
    const ushort HidServiceId = 0x1812;
    const ushort HidInformationId = 0x2a4a;
    const ushort ReportMapId = 0x2a4b;
    const ushort ReportId = 0x2a4d;
    const ushort ControlPointId = 0x2a4c;
    const ushort ReportReferenceId = 0x2908;

    // HID spec version 1.11, no country code, normally connectable.
    static readonly byte[] HidInformation = [0x11, 0x01, 0x00, 0x02];

    GattServiceProvider? _provider;
    GattLocalCharacteristic? _input;
    GattLocalCharacteristic? _mouseInput;
    GattLocalCharacteristic? _touchpadInput;
    // Separate locks so pointer reports never wait behind keyboard reports or a paste.
    readonly SemaphoreSlim _sendLock = new(1, 1);
    readonly SemaphoreSlim _mouseSendLock = new(1, 1);
    readonly SemaphoreSlim _touchpadSendLock = new(1, 1);
    // Trackpad feature report: Surface Switch (bit 0) and Report Rate in Hz (bits 1-15).
    const int TouchpadReportRate = 60;
    volatile bool _surfaceSwitch = true;

    public event Action? ConnectionChanged;
    public event Action<string>? StatusChanged;
    public bool HasSubscriber => _input?.SubscribedClients.Count > 0;
    public bool HasMouseSubscriber => _mouseInput?.SubscribedClients.Count > 0;
    public bool HasTouchpadSubscriber => _touchpadInput?.SubscribedClients.Count > 0;

    // Cleared by the iPad to put the trackpad in Click to Wake mode.
    public bool SurfaceSwitch => _surfaceSwitch;

    public async Task StartAsync(byte[] reportMap)
    {
        var result = await GattServiceProvider.CreateAsync(Uuid(HidServiceId));
        Check(result.Error, "Create HID service");
        _provider = result.ServiceProvider;

        await CharacteristicAsync(HidInformationId, Read, HidInformation);
        await CharacteristicAsync(ReportMapId, Read, reportMap);

        _input = await CharacteristicAsync(ReportId, Read | Notify);
        AnswerReadsWithZeros(_input, HidReportMap.KeyboardInputLength);
        await ReportReferenceAsync(_input, HidReportMap.KeyboardReportId, HidReportMap.InputReport);
        _input.SubscribedClientsChanged += (_, _) => ConnectionChanged?.Invoke();

        // Phones write LED state here; the app doesn't use it but must accept it.
        var output = await CharacteristicAsync(ReportId, Read | Write | WriteWithoutResponse);
        AnswerReadsWithZeros(output, HidReportMap.KeyboardOutputLength);
        output.WriteRequested += AcceptWrite;
        await ReportReferenceAsync(output, HidReportMap.KeyboardReportId, HidReportMap.OutputReport);

        _mouseInput = await CharacteristicAsync(ReportId, Read | Notify);
        AnswerReadsWithZeros(_mouseInput, HidReportMap.MouseInputLength);
        await ReportReferenceAsync(_mouseInput, HidReportMap.MouseReportId, HidReportMap.InputReport);
        _mouseInput.SubscribedClientsChanged += (_, _) => ConnectionChanged?.Invoke();

        _touchpadInput = await CharacteristicAsync(ReportId, Read | Notify);
        AnswerReadsWithZeros(_touchpadInput, HidReportMap.TouchpadInputLength);
        await ReportReferenceAsync(_touchpadInput, HidReportMap.TouchpadReportId, HidReportMap.InputReport);
        _touchpadInput.SubscribedClientsChanged += (_, _) => ConnectionChanged?.Invoke();

        var touchpadFeature = await CharacteristicAsync(ReportId, Read | Write);
        touchpadFeature.ReadRequested += async (_, args) =>
        {
            using var deferral = args.GetDeferral();
            var request = await args.GetRequestAsync();
            var value = (TouchpadReportRate << 1) | (_surfaceSwitch ? 1 : 0);
            request.RespondWithValue(new byte[] { (byte)value, (byte)(value >> 8) }.AsBuffer());
        };
        touchpadFeature.WriteRequested += async (_, args) =>
        {
            using var deferral = args.GetDeferral();
            var request = await args.GetRequestAsync();
            if (request.Value.Length > 0)
                _surfaceSwitch = (request.Value.ToArray()[0] & 1) != 0;
            if (request.Option == GattWriteOption.WriteWithResponse)
                request.Respond();
        };
        await ReportReferenceAsync(touchpadFeature, HidReportMap.TouchpadReportId, HidReportMap.FeatureReport);

        var control = await CharacteristicAsync(ControlPointId, WriteWithoutResponse);
        control.WriteRequested += AcceptWrite;

        _provider.AdvertisementStatusChanged += (_, args) =>
            StatusChanged?.Invoke(args.Status == GattServiceProviderAdvertisementStatus.Started
                ? $"Advertising as {Environment.MachineName}. Pair from your iPad."
                : $"Bluetooth advertising: {args.Status}.");
        _provider.StartAdvertising(new GattServiceProviderAdvertisingParameters
        {
            IsConnectable = true,
            IsDiscoverable = true
        });
    }

    public async void Send(byte[] report)
    {
        try
        {
            await SendAsync(report);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"Could not send keys: {ex.Message}");
        }
    }

    public Task SendAsync(byte[] report) => NotifyAsync(_input, report, _sendLock);

    public Task SendMouseAsync(byte[] report) => NotifyAsync(_mouseInput, report, _mouseSendLock);

    public Task SendTouchpadAsync(byte[] report) => NotifyAsync(_touchpadInput, report, _touchpadSendLock);

    // Sent on every (re)connection before anything else, so the phone never
    // inherits a stuck key or button from a previous session.
    public async Task SendReleaseReportsAsync()
    {
        if (HasSubscriber)
            await SendAsync(new byte[HidReportMap.KeyboardInputLength]);
        if (HasMouseSubscriber)
            await SendMouseAsync(new byte[HidReportMap.MouseInputLength]);
        if (HasTouchpadSubscriber)
            await SendTouchpadAsync(new byte[HidReportMap.TouchpadInputLength]);
    }

    static async Task NotifyAsync(GattLocalCharacteristic? characteristic, byte[] report, SemaphoreSlim sendLock)
    {
        await sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (characteristic is null || characteristic.SubscribedClients.Count == 0)
                throw new InvalidOperationException("Phone disconnected.");

            var results = await characteristic.NotifyValueAsync(report.AsBuffer());
            if (results.Count == 0)
                throw new InvalidOperationException("Phone disconnected.");

            foreach (var result in results)
            {
                if (result.Status != GattCommunicationStatus.Success)
                    throw new InvalidOperationException($"Bluetooth notification: {result.Status}");
            }
        }
        finally
        {
            sendLock.Release();
        }
    }

    async Task<GattLocalCharacteristic> CharacteristicAsync(
        ushort uuid, GattCharacteristicProperties properties, byte[]? staticValue = null)
    {
        var result = await _provider!.Service.CreateCharacteristicAsync(Uuid(uuid),
            new GattLocalCharacteristicParameters
            {
                CharacteristicProperties = properties,
                ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
                WriteProtectionLevel = GattProtectionLevel.EncryptionRequired,
                StaticValue = staticValue?.AsBuffer()
            });
        Check(result.Error, $"Create characteristic {uuid:X4}");
        return result.Characteristic;
    }

    static async Task ReportReferenceAsync(GattLocalCharacteristic characteristic, byte reportId, byte type)
    {
        var result = await characteristic.CreateDescriptorAsync(Uuid(ReportReferenceId),
            new GattLocalDescriptorParameters
            {
                ReadProtectionLevel = GattProtectionLevel.EncryptionRequired,
                StaticValue = new byte[] { reportId, type }.AsBuffer()
            });
        Check(result.Error, "Create report reference");
    }

    static void AnswerReadsWithZeros(GattLocalCharacteristic characteristic, int length) =>
        characteristic.ReadRequested += async (_, args) =>
        {
            using var deferral = args.GetDeferral();
            var request = await args.GetRequestAsync();
            request.RespondWithValue(new byte[length].AsBuffer());
        };

    static async void AcceptWrite(GattLocalCharacteristic sender, GattWriteRequestedEventArgs args)
    {
        using var deferral = args.GetDeferral();
        var request = await args.GetRequestAsync();
        if (request.Option == GattWriteOption.WriteWithResponse)
            request.Respond();
    }

    static Guid Uuid(ushort value) => new($"{value:x8}-0000-1000-8000-00805f9b34fb");

    static void Check(BluetoothError error, string operation)
    {
        if (error != BluetoothError.Success)
            throw new InvalidOperationException($"{operation}: {error}");
    }

    public void Dispose() => _provider?.StopAdvertising();
}

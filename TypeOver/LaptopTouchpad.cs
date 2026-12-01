using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace TypeOver;

// Reads finger contacts from the laptop's Windows Precision Touchpad (HID
// Digitizer page 0x0D, Touch Pad 0x05) through Raw Input. Windows keeps
// handling the touchpad normally; this is a read-only copy of its reports.
sealed class LaptopTouchpad : IDisposable
{
    public const ushort UsagePage = 0x0d;
    public const ushort Usage = 0x05;

    const ushort GenericDesktop = 0x01, ButtonPage = 0x09;
    const ushort UsageX = 0x30, UsageY = 0x31;
    const ushort UsageTipSwitch = 0x42, UsageConfidence = 0x47;
    const ushort UsageContactId = 0x51, UsageContactCount = 0x54, UsageScanTime = 0x56;

    readonly IntPtr _preparsed;
    readonly ushort[] _fingerCollections;
    readonly ushort[] _usages = new ushort[32];

    LaptopTouchpad(IntPtr device, IntPtr preparsed, ushort[] fingerCollections, TouchpadSource source)
    {
        Device = device;
        _preparsed = preparsed;
        _fingerCollections = fingerCollections;
        Source = source;
    }

    public IntPtr Device { get; }
    public TouchpadSource Source { get; }

    // Finds the first precision touchpad, or returns null.
    public static LaptopTouchpad? Find()
    {
        uint count = 0;
        var entrySize = (uint)Marshal.SizeOf<Hid.RAWINPUTDEVICELIST>();
        if (Hid.GetRawInputDeviceList(null, ref count, entrySize) != 0 || count == 0)
            return null;
        var devices = new Hid.RAWINPUTDEVICELIST[count];
        if (Hid.GetRawInputDeviceList(devices, ref count, entrySize) == uint.MaxValue)
            return null;

        foreach (var device in devices)
        {
            if (device.Type != Hid.RIM_TYPEHID || !IsTouchpad(device.Device))
                continue;
            if (Open(device.Device) is { } touchpad)
                return touchpad;
        }
        return null;
    }

    static bool IsTouchpad(IntPtr device)
    {
        var info = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(info, (uint)info.Length);
        var size = (uint)info.Length;
        if (Hid.GetRawInputDeviceInfo(device, Hid.RIDI_DEVICEINFO, info, ref size) == uint.MaxValue)
            return false;
        // RID_DEVICE_INFO: cbSize, dwType, then RID_DEVICE_INFO_HID:
        // dwVendorId, dwProductId, dwVersionNumber, usUsagePage, usUsage.
        return BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(4)) == Hid.RIM_TYPEHID
            && BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(20)) == UsagePage
            && BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(22)) == Usage;
    }

    static LaptopTouchpad? Open(IntPtr device)
    {
        uint size = 0;
        Hid.GetRawInputDeviceInfo(device, Hid.RIDI_PREPARSEDDATA, null, ref size);
        if (size == 0)
            return null;
        var preparsed = Marshal.AllocHGlobal((int)size);
        var keep = false;
        try
        {
            if (Hid.GetRawInputDeviceInfo(device, Hid.RIDI_PREPARSEDDATA, preparsed, ref size) == uint.MaxValue)
                return null;

            var caps = new byte[64];
            if (Hid.HidP_GetCaps(preparsed, caps) != Hid.HIDP_STATUS_SUCCESS)
                return null;
            var valueCapCount = BinaryPrimitives.ReadUInt16LittleEndian(caps.AsSpan(48));
            if (valueCapCount == 0)
                return null;
            var valueCaps = new byte[valueCapCount * Hid.ValueCapsSize];
            if (Hid.HidP_GetValueCaps(Hid.HidP_Input, valueCaps, ref valueCapCount, preparsed) != Hid.HIDP_STATUS_SUCCESS)
                return null;

            List<ushort> fingers = [];
            ValueCap? x = null, y = null;
            for (var i = 0; i < valueCapCount; i++)
            {
                var cap = ValueCap.Read(valueCaps.AsSpan(i * Hid.ValueCapsSize, Hid.ValueCapsSize));
                if (cap.UsagePage != GenericDesktop)
                    continue;
                if (cap.Usage == UsageX)
                {
                    x ??= cap;
                    if (!fingers.Contains(cap.LinkCollection))
                        fingers.Add(cap.LinkCollection);
                }
                else if (cap.Usage == UsageY)
                {
                    y ??= cap;
                }
            }
            if (x is null || y is null || fingers.Count == 0)
                return null;

            var geometry = new TouchpadGeometry(
                x.Value.SizeMm ?? 100,
                y.Value.SizeMm ?? 100 * (y.Value.LogicalMax - y.Value.LogicalMin) / Math.Max(1.0, x.Value.LogicalMax - x.Value.LogicalMin));
            var source = new TouchpadSource(x.Value.LogicalMin, x.Value.LogicalMax, y.Value.LogicalMin, y.Value.LogicalMax, geometry);
            keep = true;
            return new LaptopTouchpad(device, preparsed, [.. fingers], source);
        }
        finally
        {
            if (!keep)
                Marshal.FreeHGlobal(preparsed);
        }
    }

    // Parses the RAWHID part of a WM_INPUT packet (dwSizeHid, dwCount, data).
    public IEnumerable<TouchpadInput> Parse(ReadOnlySpan<byte> rawHid)
    {
        List<TouchpadInput> inputs = [];
        if (rawHid.Length < 8)
            return inputs;
        var reportSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(rawHid);
        var reportCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(rawHid[4..]);
        if (reportSize <= 0)
            return inputs;
        for (var i = 0; i < reportCount && 8 + (i + 1) * reportSize <= rawHid.Length; i++)
        {
            var report = rawHid.Slice(8 + i * reportSize, reportSize).ToArray();
            if (ParseReport(report) is { } input)
                inputs.Add(input);
        }
        return inputs;
    }

    TouchpadInput? ParseReport(byte[] report)
    {
        int? contactCount = TryValue(report, Hid.DigitizerPage, 0, UsageContactCount, out var value) ? (int)value : null;
        var scanTime = TryValue(report, Hid.DigitizerPage, 0, UsageScanTime, out value) ? (int)value : 0;

        byte buttons = 0;
        foreach (var usage in Usages(report, ButtonPage, 0))
            if (usage is >= 1 and <= 2)
                buttons |= (byte)(1 << (usage - 1));

        List<TouchContact> contacts = [];
        foreach (var finger in _fingerCollections)
        {
            if (!TryValue(report, GenericDesktop, finger, UsageX, out var x) ||
                !TryValue(report, GenericDesktop, finger, UsageY, out var y))
                continue;
            TryValue(report, Hid.DigitizerPage, finger, UsageContactId, out var id);
            bool tip = false, confidence = false;
            foreach (var usage in Usages(report, Hid.DigitizerPage, finger))
            {
                tip |= usage == UsageTipSwitch;
                confidence |= usage == UsageConfidence;
            }
            contacts.Add(new TouchContact((int)id, tip, confidence, (int)x, (int)y));
        }

        if (contactCount is null && contacts.Count == 0)
            return null;
        return new TouchpadInput(contactCount, scanTime, buttons, contacts);
    }

    bool TryValue(byte[] report, ushort page, ushort collection, ushort usage, out uint value) =>
        Hid.HidP_GetUsageValue(Hid.HidP_Input, page, collection, usage, out value,
            _preparsed, report, (uint)report.Length) == Hid.HIDP_STATUS_SUCCESS;

    IEnumerable<ushort> Usages(byte[] report, ushort page, ushort collection)
    {
        var length = (uint)_usages.Length;
        if (Hid.HidP_GetUsages(Hid.HidP_Input, page, collection, _usages, ref length,
                _preparsed, report, (uint)report.Length) != Hid.HIDP_STATUS_SUCCESS)
            return [];
        return _usages.Take((int)length).ToArray();
    }

    public void Dispose() => Marshal.FreeHGlobal(_preparsed);

    readonly record struct ValueCap(
        ushort UsagePage, ushort LinkCollection, ushort Usage, uint UnitsExp, uint Units,
        int LogicalMin, int LogicalMax, int PhysicalMin, int PhysicalMax)
    {
        // HIDP_VALUE_CAPS field offsets (72-byte structure).
        public static ValueCap Read(ReadOnlySpan<byte> b) => new(
            BinaryPrimitives.ReadUInt16LittleEndian(b),
            BinaryPrimitives.ReadUInt16LittleEndian(b[6..]),
            BinaryPrimitives.ReadUInt16LittleEndian(b[56..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[32..]),
            BinaryPrimitives.ReadUInt32LittleEndian(b[36..]),
            BinaryPrimitives.ReadInt32LittleEndian(b[40..]),
            BinaryPrimitives.ReadInt32LittleEndian(b[44..]),
            BinaryPrimitives.ReadInt32LittleEndian(b[48..]),
            BinaryPrimitives.ReadInt32LittleEndian(b[52..]));

        // Physical extent in millimetres, if the touchpad reports one.
        public double? SizeMm
        {
            get
            {
                var range = PhysicalMax - PhysicalMin;
                if (range <= 0)
                    return null;
                var exponent = (int)(UnitsExp & 0x0f);
                if (exponent >= 8)
                    exponent -= 16;
                var perUnit = (Units & 0x0f, (Units >> 4) & 0x0f) switch
                {
                    (1, 1) => 10.0,   // SI linear: centimetres
                    (3, 1) => 25.4,   // English linear: inches
                    _ => (double?)null
                };
                if (perUnit is null)
                    return null;
                var mm = range * Math.Pow(10, exponent) * perUnit.Value;
                return mm is > 10 and < 500 ? mm : null;
            }
        }
    }
}

static class Hid
{
    public const uint RIM_TYPEHID = 2;
    public const uint RIDI_PREPARSEDDATA = 0x20000005;
    public const uint RIDI_DEVICEINFO = 0x2000000b;
    public const int HidP_Input = 0;
    public const int HIDP_STATUS_SUCCESS = 0x00110000;
    public const ushort DigitizerPage = 0x0d;
    public const int ValueCapsSize = 72;

    [StructLayout(LayoutKind.Sequential)]
    public struct RAWINPUTDEVICELIST
    {
        public IntPtr Device;
        public uint Type;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetRawInputDeviceList([Out] RAWINPUTDEVICELIST[]? list, ref uint count, uint size);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, byte[]? data, ref uint size);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetRawInputDeviceInfo(IntPtr device, uint command, IntPtr data, ref uint size);

    [DllImport("hid.dll")]
    public static extern int HidP_GetCaps(IntPtr preparsed, [Out] byte[] caps);

    [DllImport("hid.dll")]
    public static extern int HidP_GetValueCaps(int reportType, [Out] byte[] valueCaps, ref ushort length, IntPtr preparsed);

    [DllImport("hid.dll")]
    public static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection,
        ushort usage, out uint value, IntPtr preparsed, byte[] report, uint reportLength);

    [DllImport("hid.dll")]
    public static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection,
        [Out] ushort[] usageList, ref uint usageLength, IntPtr preparsed, byte[] report, uint reportLength);
}

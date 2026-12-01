namespace TypeOver;

// Physical size of the trackpad surface described to the iPad.
sealed record TouchpadGeometry(double WidthMm, double HeightMm)
{
    // Apple's example trackpad (Accessory Design Guidelines, 14.3.2).
    public static readonly TouchpadGeometry Default = new(92.1, 50.6);

    // Apple's example resolution: about 0.083 mm per logical unit, in a 12-bit field.
    const double ResolutionMm = 0.083;

    public int LogicalMaxX => LogicalMax(WidthMm);
    public int LogicalMaxY => LogicalMax(HeightMm);
    public int PhysicalMaxX => Tenths(WidthMm);
    public int PhysicalMaxY => Tenths(HeightMm);

    static int LogicalMax(double mm) => Math.Clamp((int)Math.Round(mm / ResolutionMm), 16, 4095);
    static int Tenths(double mm) => Math.Clamp((int)Math.Round(mm * 10), 1, 32767);
}

// Composite HID report map: a keyboard (report ID 1), a mouse (report ID 2) and
// a multitouch trackpad (report ID 3). Over HOGP each report has its own
// characteristic, identified by its Report Reference descriptor, so
// notification payloads do not include the report ID.
//
// iPadOS only gives a trackpad gestures, momentum scrolling and its own
// pointer acceleration when the trackpad is a Digitizer Touch Pad collection
// in the same report map as the keyboard (Apple Accessory Design Guidelines,
// 14.2 "Keyboards Integrating a Trackpad", iPadOS 14.5 and later). The
// trackpad collection follows Apple's example in 14.3.2, with four contacts so
// a report fits a single default-size BLE notification.
static class HidReportMap
{
    public const byte KeyboardReportId = 1;
    public const byte MouseReportId = 2;
    public const byte TouchpadReportId = 3;
    public const byte InputReport = 1;
    public const byte OutputReport = 2;
    public const byte FeatureReport = 3;

    public const int KeyboardInputLength = 8;
    public const int KeyboardOutputLength = 1;
    public const int MouseInputLength = 7;
    public const int TouchpadContacts = 4;
    public const int TouchpadInputLength = 3 + 4 * TouchpadContacts;
    public const int TouchpadFeatureLength = 2;

    public static readonly byte[] Bytes = Build(TouchpadGeometry.Default);

    public static byte[] Build(TouchpadGeometry touchpad)
    {
        List<byte> map =
        [
            // Keyboard: modifiers, a reserved byte and six key codes in; five LED bits out.
            0x05, 0x01,       // Usage Page (Generic Desktop)
            0x09, 0x06,       // Usage (Keyboard)
            0xa1, 0x01,       // Collection (Application)
            0x85, KeyboardReportId,
            0x05, 0x07, 0x19, 0xe0, 0x29, 0xe7, // Usage Page (Keyboard), modifiers E0-E7
            0x15, 0x00, 0x25, 0x01, 0x75, 0x01,
            0x95, 0x08, 0x81, 0x02,             // 8 x 1 bit, Input (Data, Var, Abs)
            0x95, 0x01, 0x75, 0x08, 0x81, 0x01, // reserved byte, Input (Const)
            0x95, 0x05, 0x75, 0x01, 0x05, 0x08,
            0x19, 0x01, 0x29, 0x05, 0x91, 0x02, // 5 LEDs, Output (Data, Var, Abs)
            0x95, 0x01, 0x75, 0x03, 0x91, 0x01, // LED padding, Output (Const)
            0x95, 0x06, 0x75, 0x08, 0x15, 0x00,
            0x25, 0x65, 0x05, 0x07, 0x19, 0x00,
            0x29, 0x65, 0x81, 0x00,             // 6 key codes, Input (Data, Array)
            0xc0,             // End Collection

            // Mouse: 3 buttons + 5 bits padding, X/Y 16-bit relative, wheel and pan 8-bit relative.
            0x05, 0x01,       // Usage Page (Generic Desktop)
            0x09, 0x02,       // Usage (Mouse)
            0xa1, 0x01,       // Collection (Application)
            0x85, MouseReportId,
            0x09, 0x01,       //   Usage (Pointer)
            0xa1, 0x00,       //   Collection (Physical)
            0x05, 0x09, 0x19, 0x01, 0x29, 0x03, // Usage Page (Button), buttons 1-3
            0x15, 0x00, 0x25, 0x01,
            0x95, 0x03, 0x75, 0x01, 0x81, 0x02, // 3 x 1 bit, Input (Data, Var, Abs)
            0x95, 0x01, 0x75, 0x05, 0x81, 0x03, // 5 bits padding, Input (Const, Var)
            0x05, 0x01, 0x09, 0x30, 0x09, 0x31, // Usage Page (Generic Desktop), X, Y
            0x16, 0x01, 0x80, 0x26, 0xff, 0x7f, // Logical -32767..32767
            0x75, 0x10, 0x95, 0x02, 0x81, 0x06, // 2 x 16 bits, Input (Data, Var, Rel)
            0x09, 0x38,                         // Usage (Wheel)
            0x15, 0x81, 0x25, 0x7f,             // Logical -127..127
            0x75, 0x08, 0x95, 0x01, 0x81, 0x06, // 1 x 8 bits, Input (Data, Var, Rel)
            0x05, 0x0c, 0x0a, 0x38, 0x02,       // Usage Page (Consumer), Usage (AC Pan)
            0x15, 0x81, 0x25, 0x7f,
            0x75, 0x08, 0x95, 0x01, 0x81, 0x06, // 1 x 8 bits, Input (Data, Var, Rel)
            0xc0,             //   End Collection
            0xc0,             // End Collection

            // Trackpad: scan time, 2 buttons, then per contact tip switch,
            // confidence, 6-bit transducer index and 12-bit X and Y.
            0x05, 0x0d,       // Usage Page (Digitizer)
            0x09, 0x05,       // Usage (Touch Pad)
            0xa1, 0x01,       // Collection (Application)
            0x85, TouchpadReportId,
            0x15, 0x00, 0x27, 0xff, 0xff, 0x00, 0x00, // Logical 0..65535
            0x09, 0x56,                         // Usage (Scan Time), 100 us units
            0x75, 0x10, 0x95, 0x01, 0x81, 0x02, // 1 x 16 bits, Input (Data, Var, Abs)
            0x25, 0x01, 0x75, 0x01,
            0x09, 0x57, 0xb1, 0x02,             // Surface Switch, Feature (1 bit)
            0x26, 0xff, 0x7f, 0x75, 0x0f,
            0x09, 0xa1, 0xb1, 0x02,             // Report Rate, Feature (15 bits)
            0x05, 0x09, 0x25, 0x01,             // Usage Page (Button)
            0x19, 0x01, 0x29, 0x02,             // Buttons 1-2
            0x95, 0x02, 0x75, 0x01, 0x81, 0x02, // 2 x 1 bit, Input (Data, Var, Abs)
            0x95, 0x06, 0x81, 0x01,             // 6 bits padding, Input (Const)
        ];

        for (var contact = 0; contact < TouchpadContacts; contact++)
        {
            map.AddRange(
            [
                0x05, 0x0d, 0x09, 0x22, 0xa1, 0x00, // Usage Page (Digitizer), Finger, Collection (Physical)
                0x35, 0x00, 0x45, 0x00, 0x55, 0x00, 0x65, 0x00, // reset physical range and unit
                0x15, 0x00, 0x25, 0x01,
                0x09, 0x42, 0x09, 0x47,             // Tip Switch, Confidence
                0x75, 0x01, 0x95, 0x02, 0x81, 0x02, // 2 x 1 bit, Input (Data, Var, Abs)
                0x09, 0x38, 0x25, 0x05,             // Transducer Index, Logical 0..5
                0x75, 0x06, 0x95, 0x01, 0x81, 0x02, // 1 x 6 bits, Input (Data, Var, Abs)
                0x05, 0x01,                         // Usage Page (Generic Desktop)
                0x46, Lo(touchpad.PhysicalMaxX), Hi(touchpad.PhysicalMaxX),
                0x26, Lo(touchpad.LogicalMaxX), Hi(touchpad.LogicalMaxX),
                0x75, 0x0c,                         // Report Size (12)
                0x55, 0x0e, 0x65, 0x11,             // Unit Exponent (-2), Unit (cm): physical in 0.1 mm
                0x09, 0x30, 0x81, 0x02,             // X, Input (Data, Var, Abs)
                0x46, Lo(touchpad.PhysicalMaxY), Hi(touchpad.PhysicalMaxY),
                0x26, Lo(touchpad.LogicalMaxY), Hi(touchpad.LogicalMaxY),
                0x09, 0x31, 0x81, 0x02,             // Y, Input (Data, Var, Abs)
                0xc0                                // End Collection
            ]);
        }

        map.Add(0xc0);        // End Collection
        return [.. map];
    }

    static byte Lo(int value) => (byte)value;
    static byte Hi(int value) => (byte)(value >> 8);
}

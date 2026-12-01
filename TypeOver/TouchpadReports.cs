namespace TypeOver;

// One finger as reported by the laptop's precision touchpad, in its own
// logical coordinates.
readonly record struct TouchContact(int Id, bool Tip, bool Confidence, int X, int Y);

// One HID input report from the laptop's touchpad. ContactCount is null when
// the report has no Contact Count usage.
sealed record TouchpadInput(int? ContactCount, int ScanTime, byte Buttons, IReadOnlyList<TouchContact> Contacts);

// A complete touchpad frame: every contact touching (or just lifted) at one scan.
sealed record TouchpadFrame(int ScanTime, byte Buttons, IReadOnlyList<TouchContact> Contacts);

// The laptop touchpad's coordinate space.
sealed record TouchpadSource(int MinX, int MaxX, int MinY, int MaxY, TouchpadGeometry Geometry);

// Windows precision touchpads may split one frame over several reports
// ("hybrid mode"): the first carries the total Contact Count, the rest carry 0.
// This joins them back into whole frames.
sealed class TouchpadFrameAssembler
{
    readonly List<TouchContact> _contacts = [];
    int _remaining;
    int _scanTime;
    byte _buttons;

    public TouchpadFrame? Add(TouchpadInput input)
    {
        var count = input.ContactCount ?? input.Contacts.Count;
        if (_remaining == 0 || count > 0)
        {
            // Start of a frame. A non-zero count mid-frame means a report was
            // lost; start over rather than mix two scans.
            _contacts.Clear();
            _remaining = count;
            _scanTime = input.ScanTime;
        }
        _buttons = input.Buttons;

        // Finger slots beyond the remaining count are unused filler.
        var take = Math.Min(_remaining, input.Contacts.Count);
        for (var i = 0; i < take; i++)
            _contacts.Add(input.Contacts[i]);
        _remaining -= take;

        if (_remaining > 0)
            return null;
        _remaining = 0;
        return new TouchpadFrame(_scanTime, _buttons, [.. _contacts]);
    }

    public void Reset()
    {
        _contacts.Clear();
        _remaining = 0;
    }
}

// Builds the iPad's trackpad input reports (report ID 3, without the ID byte):
// scan time, buttons, then per slot tip switch, confidence, transducer index
// and 12-bit X/Y. Follows Apple's example reports (Accessory Design Guidelines
// 14.3.3): a lifted contact is sent once with Tip cleared, Confidence still set
// and its last coordinates, and is zeroed in the next report.
sealed class TouchpadReportBuilder(TouchpadSource source)
{
    const int Slots = HidReportMap.TouchpadContacts;

    readonly Slot?[] _slots = new Slot?[Slots];
    byte _buttons;
    readonly TouchpadGeometry _target = source.Geometry;

    sealed class Slot
    {
        public int Id;
        public bool Tip;
        public bool Confidence;
        public int X;
        public int Y;
    }

    public bool HasContacts => _slots.Any(slot => slot is not null);

    // Extra mirroring for touchpads whose axes run the other way.
    public bool FlipX { get; set; }
    public bool FlipY { get; set; }

    // Returns the report and whether a contact touched down or lifted, which
    // the sender must never coalesce away.
    public (byte[] Report, bool Transition) Build(TouchpadFrame frame)
    {
        var transition = ClearLifted();
        // Clicks and releases must be delivered too, never merged into movement.
        var buttons = (byte)(frame.Buttons & 0x03);
        transition |= buttons != _buttons;
        _buttons = buttons;
        var seen = new bool[Slots];

        foreach (var contact in frame.Contacts)
        {
            var index = Array.FindIndex(_slots, slot => slot?.Id == contact.Id);
            if (index < 0)
            {
                // A lift for a contact we never saw, or no free slot: ignore it.
                if (!contact.Tip)
                    continue;
                index = Array.IndexOf(_slots, null);
                if (index < 0)
                    continue;
                _slots[index] = new Slot { Id = contact.Id };
                transition = true;
            }

            var slot = _slots[index]!;
            seen[index] = true;
            if (contact.Tip)
            {
                slot.Tip = true;
                slot.Confidence = contact.Confidence;
                slot.X = Scale(contact.X, source.MinX, source.MaxX, _target.LogicalMaxX, FlipX);
                // Windows precision touchpads count Y from the top edge down; the
                // iPad's trackpad Y runs the other way, so it is always flipped.
                slot.Y = Scale(contact.Y, source.MinY, source.MaxY, _target.LogicalMaxY, !FlipY);
            }
            else
            {
                // Lift: keep the last coordinates and confidence.
                slot.Tip = false;
                transition = true;
            }
        }

        // A contact that vanished without a lift report is lifted now.
        for (var i = 0; i < Slots; i++)
        {
            if (_slots[i] is { } slot && !seen[i] && slot.Tip)
            {
                slot.Tip = false;
                transition = true;
            }
        }

        return (Encode(frame.ScanTime, frame.Buttons), transition);
    }

    // Reports that release everything: a lift report if any contact is
    // touching, then an all-zero report. Resets the builder.
    public List<byte[]> BuildRelease(int scanTime)
    {
        List<byte[]> reports = [];
        if (_slots.Any(slot => slot is { Tip: true }))
        {
            foreach (var slot in _slots)
                if (slot is not null)
                    slot.Tip = false;
            reports.Add(Encode(scanTime, 0));
        }
        Reset();
        reports.Add(new byte[HidReportMap.TouchpadInputLength]);
        return reports;
    }

    public void Reset()
    {
        Array.Clear(_slots);
        _buttons = 0;
    }

    bool ClearLifted()
    {
        var any = false;
        for (var i = 0; i < Slots; i++)
        {
            if (_slots[i] is { Tip: false })
            {
                _slots[i] = null;
                any = true;
            }
        }
        return any;
    }

    byte[] Encode(int scanTime, byte buttons)
    {
        var report = new byte[HidReportMap.TouchpadInputLength];
        report[0] = (byte)scanTime;
        report[1] = (byte)(scanTime >> 8);
        report[2] = (byte)(buttons & 0x03);
        for (var i = 0; i < Slots; i++)
        {
            if (_slots[i] is not { } slot)
                continue;
            var offset = 3 + 4 * i;
            report[offset] = (byte)((slot.Tip ? 1 : 0) | (slot.Confidence ? 2 : 0) | (i << 2));
            report[offset + 1] = (byte)slot.X;
            report[offset + 2] = (byte)(((slot.X >> 8) & 0x0f) | ((slot.Y & 0x0f) << 4));
            report[offset + 3] = (byte)(slot.Y >> 4);
        }
        return report;
    }

    static int Scale(int value, int min, int max, int targetMax, bool flip)
    {
        var scaled = max <= min ? 0 : Math.Clamp((int)Math.Round((double)(value - min) * targetMax / (max - min)), 0, targetMax);
        return flip ? targetMax - scaled : scaled;
    }
}

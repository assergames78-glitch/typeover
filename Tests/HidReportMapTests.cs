using TypeOver;
using Xunit;

namespace TypeOver.Tests;

public sealed class HidReportMapTests
{
    // Minimal HID report descriptor walker: sums field bits per (report ID, main item type).
    static (Dictionary<(int Id, string Kind), int> Bits, int MaxDepth, int FinalDepth) Walk(byte[] map)
    {
        var bits = new Dictionary<(int, string), int>();
        int reportId = 0, size = 0, count = 0, depth = 0, maxDepth = 0;
        for (var i = 0; i < map.Length;)
        {
            var prefix = map[i];
            var length = (prefix & 0x03) == 3 ? 4 : prefix & 0x03;
            var value = 0;
            for (var b = 0; b < length; b++)
                value |= map[i + 1 + b] << (8 * b);
            switch (prefix & 0xfc)
            {
                case 0x84: reportId = value; break;
                case 0x74: size = value; break;
                case 0x94: count = value; break;
                case 0xa0: maxDepth = Math.Max(maxDepth, ++depth); break;
                case 0xc0: depth--; break;
                case 0x80: Add("input"); break;
                case 0x90: Add("output"); break;
                case 0xb0: Add("feature"); break;
            }
            i += 1 + length;
        }
        return (bits, maxDepth, depth);

        void Add(string kind) =>
            bits[(reportId, kind)] = bits.GetValueOrDefault((reportId, kind)) + size * count;
    }

    [Fact]
    public void ReportMapLengthDoesNotDependOnTouchpadSize() =>
        Assert.Equal(HidReportMap.Bytes.Length, HidReportMap.Build(new TouchpadGeometry(130.5, 80.2)).Length);

    [Fact]
    public void TouchpadIsADigitizerTouchPadWithFourFingers()
    {
        var map = HidReportMap.Bytes;
        var touchpad = IndexOf(map, [0x05, 0x0d, 0x09, 0x05, 0xa1, 0x01, 0x85, 0x03]);
        Assert.True(touchpad > 0);
        var fingers = 0;
        for (var i = touchpad; (i = IndexOf(map[(i + 1)..], [0x09, 0x22, 0xa1, 0x00]) is var next && next >= 0 ? i + 1 + next : -1) >= 0;)
            fingers++;
        Assert.Equal(HidReportMap.TouchpadContacts, fingers);
        // Surface Switch and Report Rate feature usages, as Apple requires.
        Assert.True(IndexOf(map, [0x09, 0x57, 0xb1, 0x02]) > touchpad);
        Assert.True(IndexOf(map, [0x09, 0xa1, 0xb1, 0x02]) > touchpad);
    }

    [Fact]
    public void CollectionsAreBalanced()
    {
        var (_, maxDepth, finalDepth) = Walk(HidReportMap.Bytes);
        Assert.Equal(0, finalDepth);
        Assert.Equal(2, maxDepth);
        Assert.Equal(0xc0, HidReportMap.Bytes[^1]);
    }

    [Fact]
    public void ReportSizesMatchHogpPayloads()
    {
        var (bits, _, _) = Walk(HidReportMap.Bytes);
        Assert.Equal(HidReportMap.KeyboardInputLength * 8, bits[(1, "input")]);
        Assert.Equal(HidReportMap.KeyboardOutputLength * 8, bits[(1, "output")]);
        Assert.Equal(HidReportMap.MouseInputLength * 8, bits[(2, "input")]);
        Assert.Equal(HidReportMap.TouchpadInputLength * 8, bits[(3, "input")]);
        Assert.Equal(HidReportMap.TouchpadFeatureLength * 8, bits[(3, "feature")]);
        Assert.Equal(5, bits.Count);
        Assert.Equal(8, new PressedKeys().ToBytes().Length);
    }

    [Fact]
    public void DeclaresKeyboardAndMouseApplicationsWithReportIds()
    {
        var map = HidReportMap.Bytes;
        Assert.Equal(new byte[] { 0x05, 0x01, 0x09, 0x06, 0xa1, 0x01, 0x85, 0x01 }, map[..8]);
        var mouse = IndexOf(map, [0x05, 0x01, 0x09, 0x02, 0xa1, 0x01, 0x85, 0x02]);
        Assert.True(mouse > 0);
        // Consumer page AC Pan is present for horizontal scrolling.
        Assert.True(IndexOf(map, [0x05, 0x0c, 0x0a, 0x38, 0x02]) > mouse);
        // Wheel usage with a signed 8-bit relative field.
        Assert.True(IndexOf(map, [0x09, 0x38, 0x15, 0x81, 0x25, 0x7f, 0x75, 0x08, 0x95, 0x01, 0x81, 0x06]) > mouse);
        // X and Y as two signed 16-bit relative fields.
        Assert.True(IndexOf(map, [0x16, 0x01, 0x80, 0x26, 0xff, 0x7f, 0x75, 0x10, 0x95, 0x02, 0x81, 0x06]) > mouse);
    }

    static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
                return i;
        return -1;
    }
}

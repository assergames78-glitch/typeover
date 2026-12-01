using System.Windows.Input;
using TypeOver;
using Xunit;

namespace TypeOver.Tests;

public sealed class PressedKeysTests
{
    // HID modifier bits: 1 LCtrl, 2 LShift, 4 LAlt, 8 LGUI (Command),
    // 16 RCtrl, 32 RShift, 64 RAlt, 128 RGUI.
    [Theory]
    [InlineData(Key.LeftCtrl, 8)]
    [InlineData(Key.RightCtrl, 128)]
    [InlineData(Key.LWin, 1)]
    [InlineData(Key.RWin, 16)]
    [InlineData(Key.LeftAlt, 4)]
    [InlineData(Key.RightAlt, 64)]
    [InlineData(Key.LeftShift, 2)]
    public void CtrlAsCommandLayout(Key key, int modifier)
    {
        var keys = new PressedKeys { CtrlAsCommand = true };
        keys.Press(key);
        Assert.Equal(modifier, keys.ToBytes()[0]);
    }

    [Theory]
    [InlineData(Key.LeftCtrl, 1)]
    [InlineData(Key.RightCtrl, 16)]
    [InlineData(Key.LWin, 8)]
    [InlineData(Key.RWin, 128)]
    [InlineData(Key.LeftAlt, 4)]
    public void ClassicLayout(Key key, int modifier)
    {
        var keys = new PressedKeys();
        keys.Press(key);
        Assert.Equal(modifier, keys.ToBytes()[0]);
    }

    [Fact]
    public void CtrlCBecomesCommandC()
    {
        var keys = new PressedKeys { CtrlAsCommand = true };
        keys.Press(Key.LeftCtrl);
        keys.Press(Key.C);
        Assert.Equal(new byte[] { 8, 0, 0x06, 0, 0, 0, 0, 0 }, keys.ToBytes());

        keys.Release(Key.C);
        keys.Release(Key.LeftCtrl);
        Assert.Equal(new byte[8], keys.ToBytes());
    }

    [Fact]
    public void LayoutIsOnByDefaultInSettings() => Assert.True(new Settings().CtrlAsCommand);
}

# TypeOver

Use your Windows PC keyboard and trackpad to control your phone or iPad over Bluetooth. No phone app required.

![Illustration of a laptop and a phone, with keycaps spelling "Hello" flowing from the laptop to the phone's notes app.](typeover.png)

[Download the latest release](https://github.com/SaqibS/typeover/releases/latest)

For Windows 11. Download `TypeOver.exe` under Assets.

TypeOver makes your PC appear as a Bluetooth keyboard and mouse. Pair your phone or iPad once, press Enter to start controlling it, and press Escape when you're done.

## Why I Built This

I type much faster on a physical keyboard than on my phone. I often have my laptop with me, so TypeOver turns it into a Bluetooth keyboard without requiring an app on the phone.

For example, I can fill in a form on my phone using my laptop's keyboard, without moving the form to my laptop.

## Get Started

1. On your Windows PC, download `TypeOver.exe` from the [latest release](https://github.com/SaqibS/typeover/releases/latest).
2. Enable Bluetooth on your PC and phone, then start TypeOver.
3. Wait for the message `Advertising as <PC name>. Pair from your iPad.`
4. Open your phone's or iPad's Bluetooth settings and pair with your PC. Complete any pairing prompts shown by Windows or the device.
5. Once the device is ready, TypeOver displays `Press Enter to control iPad (keyboard + trackpad). Press Ctrl+Shift+V to paste.`
6. Press Enter to start. Your keyboard and trackpad now control the device, and TypeOver shows `Controlling iPad. Press Esc or Ctrl+Shift+F12 to stop.` You can also press Ctrl+Shift+V (or Ctrl+V) to paste the Windows clipboard without starting capture.
7. Press Escape to stop. The cursor is given back to your PC immediately.

Keep TypeOver focused while controlling the device. Closing the app stops Bluetooth advertising.

> **Upgrading from an earlier version?** The Bluetooth report map changed to add the trackpad, and iOS/iPadOS caches it. On the iPad, open Settings > Bluetooth, tap the info button next to your PC, choose **Forget This Device**, then pair again. Until you do, the iPad keeps treating TypeOver as a keyboard only and TypeOver will say the trackpad isn't enabled.

## Trackpad and Mouse

With trackpad forwarding on, your laptop's touchpad controls the iPad's pointer. TypeOver can send it in two ways:

**As a real trackpad (default, iPadOS 14.5 and later).** If your laptop has a Windows Precision Touchpad, TypeOver forwards your actual finger positions, so the iPad treats it exactly like a trackpad built into a keyboard. You get iPadOS's own pointer feel and all its trackpad gestures:

* Smooth two-finger scrolling with momentum, in the direction set on the iPad.
* Tap or click to click, two-finger tap or click for secondary click, click and drag.
* Double-tap and hold to drag: tap once, then touch again and keep your finger down (or start moving) to drag. iPadOS has no tap-drag of its own for trackpads, so TypeOver holds the trackpad button down for as long as that second touch lasts. Taps are never delayed: the first tap is an ordinary click (on a home-screen icon it opens the app, so move icons with a long press as usual), and a quick double tap is left to the iPad.
* Pinch to zoom, and three-finger swipes to go home, open the app switcher and switch apps.
* Tracking speed, scroll direction and tap to click are set on the iPad in **Settings > General > Trackpad**.

This follows Apple's *Accessory Design Guidelines*, section 14.2 "Keyboards Integrating a Trackpad": the trackpad is a HID Digitizer "Touch Pad" in the same report map as the keyboard. TypeOver reports up to four fingers.

Windows still handles your touchpad's own three- and four-finger gestures. They open Task View or switch desktops, which switches away from TypeOver and stops control. To use those gestures on the iPad, set **Three-finger gestures** and **Four-finger gestures** to **Nothing** in Windows Settings > Bluetooth & devices > Touchpad (TypeOver's settings panel has a link).

**As a mouse.** If you turn off "Act as a real trackpad", or the laptop has no precision touchpad, TypeOver sends a standard Bluetooth mouse instead. This works with older iPadOS versions, but iPadOS gives mice no trackpad gestures, and scrolling moves in steps without momentum.

* Move the pointer, click or tap to click, right-click (two-finger tap or click), and middle-click.
* Two-finger scrolling and mouse wheels scroll vertically and horizontally.

Typing keeps working at the same time in both modes.

While capturing, your PC's cursor stays visible but is confined to the inside of the TypeOver window. It is kept off the title bar, the taskbar and the screen edges, so clicks can't land in other apps or open the taskbar. Clicks inside the window go to the iPad, not to TypeOver's own buttons. Capture only starts from Enter; clicking the window doesn't start it.

### Stopping capture

Every one of these stops capture, frees your PC's cursor, and tells the device that no keys or buttons are held:

* **Esc** in TypeOver.
* **Ctrl+Shift+F12**, a global hotkey that works even if TypeOver doesn't have focus.
* **Switching away**: Alt+Tab, clicking another window, Win key menus, Ctrl+Alt+Del or the lock screen. After you come back, capture stays off until you press Enter again.
* **Watchdog**: if TypeOver's window stops responding for more than 2 seconds, a background thread frees the cursor and stops capture.
* **Windows releasing the cursor** (for example a UAC prompt) while capturing.
* **Disconnecting** the device, **closing** TypeOver, or an unexpected error.

Each time the device connects or reconnects, TypeOver sends "nothing pressed" keyboard and mouse reports before anything else, so a key or button can never stay stuck.

### Settings

The settings panel at the bottom of the window has:

* **Ctrl key sends Command**: the Mac-style layout described in Modifier Keys. On by default.
* **Forward trackpad to iPad**: turn off to use TypeOver as a keyboard only, as before. The cursor is then not confined.
* **Act as a real trackpad**: send finger positions so the iPad gets trackpad gestures (see above). Shown when the laptop has a precision touchpad.
* **Double-tap and hold to drag** (trackpad mode only): see above. On by default.
* **Reverse left/right** and **Reverse up/down** (trackpad mode only): mirror the touchpad surface if the pointer moves the wrong way on your laptop. Not needed for standard Windows precision touchpads.
* **Pointer speed** and **Scroll speed** (mouse mode only): 0.25x to 4x.
* **Invert scroll** (mouse mode only): reverse vertical and horizontal scrolling. By default the iPad scrolls the same way your laptop does, assuming the iPad's **Natural Scrolling** (Settings > General > Trackpad & Mouse) is on, which is the default. If you turn Natural Scrolling off on the iPad, turn Invert scroll on.

Settings can only be changed while not capturing. They are saved to `%APPDATA%\TypeOver\settings.json`.

## Modifier Keys

By default TypeOver uses a Mac-style layout, so the shortcuts your fingers already know do the same thing on the iPad:

| PC key | iPad key | Examples |
|---|---|---|
| Ctrl | Command | Ctrl+C, Ctrl+V, Ctrl+Z, Ctrl+A copy, paste, undo, select all. Ctrl+Space opens Spotlight, Ctrl+H goes home, hold Ctrl and tap Tab for the app switcher. |
| Alt | Option | Alt+Arrow moves by word; Alt+letter types accented characters. |
| Windows key | Control | |

Windows keeps most Windows-key and Alt+Tab shortcuts for itself, which is why Command is on Ctrl. To send keys as labelled instead (Ctrl as Control, Windows key as Command), turn off **Ctrl key sends Command** in the settings panel.

## Pasting from the Clipboard

With your phone connected and TypeOver focused, press Ctrl+Shift+V to send Windows clipboard text as keystrokes. This works in both ready and typing modes. When you are not controlling the device, Ctrl+V also pastes. While controlling it, Ctrl+V is Command+V and pastes the iPad's own clipboard. (With **Ctrl key sends Command** turned off, Ctrl+V pastes the Windows clipboard as in earlier versions.)

Keep TypeOver focused until the paste finishes. Press Escape or click the button to cancel (while the trackpad is forwarded, clicks go to the device, so use Escape). Switching away or disconnecting the phone also stops pasting and typing. Other keystrokes are ignored during a paste.

Clipboard paste supports common characters using a US keyboard layout. Unsupported characters such as emoji or accented letters are rejected rather than partially pasted.

Pasting text containing tabs or line breaks may move between fields or submit a form, depending on the phone app.

## Supported Keys and Limitations

* Your PC's Bluetooth adapter must support Bluetooth Low Energy advertising, and your phone must support Bluetooth keyboards.
* You can use letters, numbers, common punctuation, arrow and navigation keys, F1-F12, and the numeric keypad.
* Ctrl, Shift, Alt, and Windows keys are supported (see Modifier Keys). What shortcuts do depends on your phone and the app you're using.
* Ctrl+Shift+V is reserved for pasting the Windows clipboard and is not sent to the phone (Ctrl+V instead, with Ctrl key sends Command turned off).
* Esc and Ctrl+Shift+F12 are reserved for stopping capture and are not sent to the phone.
* Mice with more than three buttons send only left, right and middle clicks.
* Windows may intercept system shortcuts before TypeOver can handle them.

## Feedback

Found a bug or have an idea? [Open an issue](https://github.com/SaqibS/typeover/issues). For bugs, please provide as much detail as possible, including your Windows version, phone model and OS version.

Using TypeOver? I'd love to hear how it's working for you. Email [me@saqibshaikh.com](mailto:me@saqibshaikh.com).

## Development

TypeOver is built in C# with .NET and WPF. It uses the Windows GATT APIs to advertise a Bluetooth Low Energy HID device with a composite report map: a keyboard (report ID 1, with an LED output report) and a mouse (report ID 2: three buttons, 16-bit X/Y, 8-bit wheel and 8-bit AC Pan) and a multitouch trackpad (report ID 3: Digitizer Touch Pad with scan time, two buttons, four fingers with tip switch, confidence, transducer index and 12-bit X/Y, plus a Surface Switch/Report Rate feature report). The trackpad's physical size in the report map is read from the laptop's touchpad. In trackpad mode the laptop touchpad's raw contacts are read with Raw Input and the HID parser (`HidP_*`); Windows' split "hybrid mode" reports are joined into whole frames, and touch-down and lift reports are never dropped. Each report has its own characteristic, identified by its Report Reference descriptor, so notifications don't include the report ID. Trackpad input is read with Windows Raw Input, plus `WM_MOUSEWHEEL`/`WM_MOUSEHWHEEL` for precision-touchpad scrolling. Movement is accumulated and sent about every 10 ms, button changes are sent immediately, and movement that can't be sent within one flush interval is dropped rather than replayed late. The phone uses its built-in Bluetooth keyboard support, so no companion app is needed.

To build and run from source, install the .NET 11 SDK on Windows, clone this repository, and run:

```powershell
cd TypeOver
dotnet build
dotnet run
```

Run the unit tests from the `Tests` directory:

```powershell
dotnet test
```

The tests use an in-memory sender and a fake capture host. They do not access Bluetooth, clip the cursor, or send input to a phone. They cover the report map layout, mouse report building and accumulation, and the capture state machine's exit paths.

Publish a release from the `TypeOver` directory:

```powershell
dotnet publish --arch x64 -p:Version=<version>
```

Replace `<version>` with the release version.

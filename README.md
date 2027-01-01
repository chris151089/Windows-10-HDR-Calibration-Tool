<img width="3840" height="2160" alt="windows 10 hdr Calibration tool" src="https://github.com/user-attachments/assets/5358c7bd-0f40-47c6-b18e-822120d80245" />
# Windows 10 HDR Calibration Tool

HDR calibration for Windows 10, modelled on the "Windows HDR Calibration" app that is only available for Windows 11.
A single EXE with no extra dependencies. The user interface is available in English and German; it follows the Windows language and can be switched on the start page.

## What it does

Six steps, each with its own test pattern:

1. Black level
2. Peak brightness on a small area (10 %)
3. Full-screen brightness
4. Color saturation (optional, 80–150 %)
5. Desktop brightness: the same value as "SDR content brightness balance" in the Windows settings
6. Desktop gamma (optional, off by default): gamma 1.8 to 2.6 (default 2.2) instead of the sRGB curve

Saturation and gamma affect the whole picture, including HDR games and HDR movies.
The gamma correction is calculated for the desktop brightness you set. If you change that brightness in Windows later, save again using "Desktop only".

The result is installed as an ICC profile with an `MHC2` tag and assigned to the display as its HDR profile.
After saving, the tool reads the values back from DXGI and shows whether Windows has applied them.

## Requirements

- Windows 10 version 2004 or later, 64-bit
- A display and graphics card with HDR turned on

Microsoft documents the `ColorProfile…` functions used here only from build 20348 onwards. They are present in Windows 10 22H2 (19045).
Windows 10 has no documented function for setting the desktop brightness, so the tool uses the undocumented `DisplayConfigSetDeviceInfo` type `0xFFFFFFEE`.

## Download

Get `Windows10HdrCalibrationTool.exe` from the [latest release](https://github.com/chris151089/Windows-10-HDR-Calibration-Tool/releases/latest). No installation is needed.
The EXE is not code-signed, so Windows SmartScreen may show a warning. You can also build it yourself.

## Build

Run `build.cmd`. It uses the C# compiler that ships with Windows.

## Use

Controls: mouse or `←`/`→` (hold `Shift` for larger steps), `Enter` for next, `Backspace` for back, `Esc` to quit.

Before calibrating, turn off dynamic tone mapping on the display or select HGiG. Otherwise the pattern disappears too late or not at all.

### Matching saturation to a reference

Saturation can only be set by comparing it with something known. Open `HDR-Reference-Colors.png` full screen on a phone and hold it next to the display:

1. Set the phone to its "Natural" color mode and turn off True Tone, night mode and automatic brightness.
2. Adjust the phone's brightness until the white patches look equally bright.
3. Move the slider until skin tones and colors look equally strong.

The match is only as accurate as the phone's display. Without a reference, leave the slider at 100 %.

### Automatic gamma switching

`Windows10HdrCalibrationTool.exe --tray` (or the "Auto gamma" button) adds an icon to the notification area.
It pauses the gamma correction while an app is running full screen on an HDR display and turns it back on afterwards.

Right-click the icon for these options:

- "Keep gamma for" sets exceptions, for example games without HDR.
- "Start with Windows" adds the tool to the current user's startup apps. It is off by default.

The tool cannot tell whether an app outputs HDR. It only checks for full screen, so videos playing in a window are not detected.
It only reads window properties and the program name, and does not interfere with other apps.

## Removing the calibration

Start the tool and choose "Remove calibration". Please don't delete the profile by hand:
Windows would keep using the values it loaded last. The tool loads the original values back before removing the profile.

## Tests

- `Windows10HdrCalibrationTool.exe --images <folder> [en|de]` renders all pages off screen and writes PNGs and measured values.
- `Windows10HdrCalibrationTool.exe --selftest <file>` briefly installs a test profile, checks that Windows applies the values, and removes it again. An existing calibration is restored afterwards.

## License

[MIT](LICENSE)

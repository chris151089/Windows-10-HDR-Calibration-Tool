<div align="center">

# Windows 10 HDR Calibration Tool

**Calibrate HDR games and your desktop on Windows 10.**<br>
Microsoft's "Windows HDR Calibration" app is only available for Windows 11. This is a free alternative.

[![Latest release](https://img.shields.io/github/v/release/chris151089/Windows-10-HDR-Calibration-Tool?label=release)](https://github.com/chris151089/Windows-10-HDR-Calibration-Tool/releases/latest)
[![MIT license](https://img.shields.io/github/license/chris151089/Windows-10-HDR-Calibration-Tool)](LICENSE)
![Windows 10 2004 or later](https://img.shields.io/badge/Windows%2010-2004%20or%20later-0078D4)

### [⬇ Download the latest version](https://github.com/chris151089/Windows-10-HDR-Calibration-Tool/releases/latest)

<img src="https://github.com/user-attachments/assets/5358c7bd-0f40-47c6-b18e-822120d80245" alt="Start page of the Windows 10 HDR Calibration Tool" width="800">

</div>

## Highlights

- **Six guided steps**, each with its own test pattern
- **Single EXE** with no installation and no extra dependencies
- **Checks the result** by reading the values back from Windows after saving
- **Automatic gamma switching** that pauses the gamma correction while an app is running full screen
- **Fully reversible**: remove the calibration from within the tool
- **English and German** user interface; it follows the Windows language and can be switched on the start page

## The six steps

| Step | What you set |
|---|---|
| 1. Black level | The darkest shade your display can still show |
| 2. Peak brightness | The brightest highlight on a small area (10 %) |
| 3. Full-screen brightness | The brightest white across the whole screen |
| 4. Color saturation | Optional, 80–150 % |
| 5. Desktop brightness | The same value as "SDR content brightness balance" in the Windows settings |
| 6. Desktop gamma | Optional, off by default. Uses gamma 1.8 to 2.6 (default 2.2) instead of the sRGB curve |

| | |
|:---:|:---:|
| <img src="docs/black-level.png" alt="Black level step with a dark checkerboard"><br>Black level | <img src="docs/saturation.png" alt="Saturation step with 24 color patches"><br>Color saturation |
| <img src="docs/desktop-brightness.png" alt="Desktop brightness step with a light and a dark sample window"><br>Desktop brightness | <img src="docs/desktop-gamma.png" alt="Desktop gamma step with dark gray and color patches"><br>Desktop gamma |

> [!NOTE]
> Saturation and gamma affect the whole picture, including HDR games and HDR movies.
> The gamma correction is calculated for the desktop brightness you set. If you change that brightness in Windows later, save again using "Desktop only".

## Getting started

1. Turn on HDR in the Windows display settings.
2. On the display, turn off dynamic tone mapping or select HGiG. Otherwise the pattern disappears too late or not at all.
3. Download `Windows10HdrCalibrationTool.exe` from the [latest release](https://github.com/chris151089/Windows-10-HDR-Calibration-Tool/releases/latest) and start it.
4. Follow the steps and choose "Save".
5. Restart any running games so that they pick up the new values.

The EXE is not code-signed, so Windows SmartScreen may show a warning. You can also [build it yourself](#build).

**Controls:** mouse or `←`/`→` (hold `Shift` for larger steps), `Enter` for next, `Backspace` for back, `Esc` to quit.

### Requirements

- 64-bit Windows 10 version 2004 or later
- A display and graphics card with HDR turned on

So far tested on one PC with Windows 10 22H2 and an NVIDIA graphics card. Reports from other systems are welcome as an [issue](https://github.com/chris151089/Windows-10-HDR-Calibration-Tool/issues).

## Matching saturation to a reference

Saturation can only be set by comparing it with something known. Open [`HDR-Reference-Colors.png`](HDR-Reference-Colors.png) full screen on a phone and hold it next to the display:

1. Set the phone to its "Natural" color mode and turn off True Tone, night mode and automatic brightness.
2. Adjust the phone's brightness until the white patches look equally bright.
3. Move the slider until skin tones and colors look equally strong.

The match is only as accurate as the phone's display. Without a reference, leave the slider at 100 %.

## Automatic gamma switching

The "Auto gamma" button (or `Windows10HdrCalibrationTool.exe --tray`) adds an icon to the notification area.
It pauses the gamma correction while an app is running full screen on an HDR display and turns it back on afterwards.
The button appears on the start page once you have saved a calibration with gamma correction, and is hidden while the icon is already running.

Right-click the icon for these options:

- "Keep gamma for" sets exceptions, for example games without HDR.
- "Start with Windows" adds the tool to the current user's startup apps. It is off by default.

The tool cannot tell whether an app outputs HDR. It only checks for full screen, so videos playing in a window are not detected.
It only reads window properties and the program name, and does not interfere with other apps.

## Removing the calibration

Start the tool and choose "Remove calibration".

> [!IMPORTANT]
> Please don't delete the profile by hand. Windows would keep using the values it loaded last.
> The tool loads the original values back before removing the profile.

<details>
<summary><h2>Technical details</h2></summary>

The result is installed as an ICC profile with an `MHC2` tag and assigned to the display as its HDR profile.
After saving, the tool reads the values back from DXGI and shows whether Windows has applied them.

Microsoft documents the `ColorProfile…` functions used here only from build 20348 onwards. They are present in Windows 10 22H2 (19045).
Windows 10 has no documented function for setting the desktop brightness, so the tool uses the undocumented `DisplayConfigSetDeviceInfo` type `0xFFFFFFEE`.

</details>

## Build

Run `build.cmd`. It uses the C# compiler that ships with Windows, so nothing else needs to be installed.

To test a build:

- `Windows10HdrCalibrationTool.exe --images <folder> [en|de]` renders all pages off screen and writes PNGs and measured values.
- `Windows10HdrCalibrationTool.exe --selftest <file>` briefly installs a test profile, checks that Windows applies the values, and removes it again. An existing calibration is restored afterwards.

## License

[MIT](LICENSE)

# Eye Fatigue Reminder

[中文](README.md) | English

A tiny transparent, always-on-top eye for Windows. It blinks slowly every 1–3 seconds as a peripheral cue to blink along, and uses a fixed 40-minute countdown to show progressively heavier eye fatigue—from slightly tired to completely exhausted—then guides you through a 5-minute rest. Runs entirely locally: no network, no third-party dependencies.

![Preview of states](docs/preview.png)

## Features

- **Blink along**: The eye blinks slowly every 1–3 seconds. It is transparent, borderless and always on top, so it stays visible in the corner of your screen without taking focus.
- **Fixed 40-minute countdown**: It does not monitor the keyboard or mouse, so pausing to think for a few seconds is never mistaken for a break. As long as it is not paused, the timer advances with real time.
- **Progressive fatigue visuals**:
  - **0–30 minutes**: Gets heavier every 5 minutes—the whole eyeball gradually flattens and sinks, tilts to one side, the upper eyelid droops at an angle, the white of the eye turns grey, faint blood vessels appear at the corners, eye bags and dark circles deepen, the eye highlight dims, and blinks become slower and heavier.
  - **30 minutes**: Very tired—heavy eyelids, sore eyes and non-stop blinking. A “Start rest” button appears beside the eye. If you keep working, the countdown continues toward 35 and 40 minutes.
  - **35 minutes**: Tears well up inside the eye, the eyeball trembles uncontrollably and the eyelids tremble along with it.
  - **40 minutes (limit)**: The whole eye collapses flat on the ground, tears stream down in two trails with dripping drops and a small puddle underneath, and it blinks rapidly as if sobbing.
- **5-minute rest and recovery**: Click “Start rest” to show a horizontal recovery bar above the eye and a recovery ring around it. The eye itself gradually recovers with the rest progress—holding back tears, getting up from the ground, reducing swelling and becoming bright again. When the bar is full, click “Rested” to reset fatigue and start the next 40-minute round.
- **Random idle motions**: Gentle random swaying and head tilting, occasional glances around, and a “slime” move every 3–5 minutes (squash, stretch and slide, then jelly-like bounce back). Tired eyes move more slowly and heavily; playful motions stop after the 30-minute mark.
- **Low interruption, lightweight**: The window never steals focus, so typing and dragging files in other apps are unaffected. It barely redraws while idle, CPU usage is close to zero, and the timer slows down outside animations.

## Quick Start

1. Download `EyeFatigueReminder.exe` from [Releases](https://github.com/Sifu1982ADS/eye-fatigue-reminder/releases/latest) and double-click it (Windows 10/11, uses the built-in .NET Framework 4.x—no installation needed).
2. **Move it**: Hold the left mouse button and drag. The position is saved to `EyeFatigueReminder.ini` next to the executable.
3. **Right-click menu**:
   - Status line: time until the next rest reminder, elapsed work time, whether the 40-minute limit is reached, remaining rest time, and so on.
   - Pause blink reminder / Resume blink reminder (the eye closes and turns grey while paused; the countdown freezes too).
   - Rest now / Start rest / Rested (changes with the current stage; also available as a small button beside the eye).
   - Size: Small (84) / Medium (112, default) / Large (144).
   - Start with Windows (runs automatically when you sign in to Windows).
   - Exit.
4. Only one instance is allowed; launching it again will not create a second eye.

> Note: The executable is not code-signed, so Windows SmartScreen may show a warning on first launch. If you downloaded it from this repository and trust the source, choose “More info → Run anyway”, or build it yourself as described below.

## Privacy

- No network access and no data collection or upload.
- No camera or microphone access; no keyboard or mouse input is logged or recorded.
- Only two local settings are stored: `EyeFatigueReminder.ini` next to the executable (position and size), and a Windows current-user startup entry if you explicitly enable “Start with Windows”.

## Build from Source

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

The script uses the .NET Framework 4.x `csc.exe` included with Windows—no Visual Studio or .NET SDK required. It produces `EyeFatigueReminder.exe`, the application icon and `docs/preview.png`.

Hidden test option: set the environment variable `EYE_FATIGUE_REMINDER_TIME_SCALE=120` before launching to compress 40 minutes into 20 seconds and the 5-minute rest into 2.5 seconds for a quick full-cycle demo (do not set it for normal use).

## Files

| File | Description |
|---|---|
| `EyeFatigueReminder.cs` | Complete C# source (WinForms + GDI+ layered window, no third-party dependencies) |
| `build.ps1` | One-command rebuild script; also regenerates the icon and preview |
| `docs/preview.png` | Preview of all states, generated by the program itself |
| `README.md` / `README_EN.md` | Chinese / English documentation |
| `LICENSE` | MIT License |

The Windows executable `EyeFatigueReminder.exe` is distributed through [Releases](https://github.com/Sifu1982ADS/eye-fatigue-reminder/releases/latest) rather than stored in the source tree.

At runtime, `EyeFatigueReminder.ini` is created next to the executable to store the window position and size; delete it to restore the default position and size.

## Acknowledgements

This project is an independent C# WinForms implementation. During design, only the following open-source projects were referenced for **design ideas and interaction patterns**; no source code was copied:

| Project | Repository | What was referenced |
|---|---|---|
| augenblick | [x71c9/augenblick](https://github.com/x71c9/augenblick) | Eyelid-like closing blink concept and eased blink motion |
| mimo (published as `mimo-pet`) | [thaleoo/mimo](https://github.com/thaleoo/mimo) | Gaze, idle/bored/sleepy behavior and lively random micro-movements of an eye-only desktop pet |
| Screen Fatigue Mirror (Fatigue Mirror) | [calebandcode/screen-fatigue-mirror](https://github.com/calebandcode/screen-fatigue-mirror) | Continuous fatigue state driving progressively tired character expressions |
| BlinkGuard | [xpogx-org/BlinkGuard](https://github.com/xpogx-org/BlinkGuard) | Optional clickable rest actions instead of forced interruptions |
| Desk Health Web | [VeniVeci/desk-health-web](https://github.com/VeniVeci/desk-health-web) | Rest flow with user-controlled choices and confirmation |

This project is not affiliated with, or endorsed by, the authors of those projects. Thanks to them for the design inspiration.

## Disclaimer

This tool is only a reminder to rest your eyes. It does not provide medical advice and is not a substitute for professional diagnosis or treatment. If you experience persistent eye pain or changes in vision, please seek medical attention.

## License

Licensed under the [MIT License](LICENSE).
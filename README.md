# Gloam

Fix washed-out SDR content in Windows HDR mode. Per-monitor gamma correction, a perceptual night mode, and verified colorimeter calibration.

[![Build](https://github.com/halideworks/gloam/actions/workflows/build.yml/badge.svg)](https://github.com/halideworks/gloam/actions/workflows/build.yml)
[![Latest release](https://img.shields.io/github/v/release/Torashin/gloam?sort=semver)](https://github.com/Torashin/gloam/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE.txt)

> **This is a fork.** It is [Torashin/gloam](https://github.com/Torashin/gloam), based on [halideworks/gloam](https://github.com/halideworks/gloam) by David Torcivia, itself descended from Dylan Raga's work (see [Credits](#credits)). What this fork adds is listed under [Changes in this fork](#changes-in-this-fork).

![Detail of a candlelit painting shown twice. Left, decoded by Windows with the sRGB curve: the dark background washes out to a flat brown-grey haze. Right, with Gloam's Gamma 2.2 correction: the background returns to a deep black the figure sits against, while the candle flames stay exactly as bright.](docs/media/hero-comparison.png)

<sub>Rendered, not photographed: the source image is pushed through the same signal path the app implements (`TransferFunctions.cs`, `LutGenerator.cs`, and the Windows SDR-in-HDR wire model), once without Gloam and once with its Gamma 2.2 LUT, then re-encoded for an ordinary SDR screen. See [`scripts/render-comparison-images.py`](scripts/render-comparison-images.py). A screenshot cannot show this: the whole problem is that what the compositor sends to the panel differs from what gets captured.</sub>

Turn HDR on in Windows and SDR content goes flat and milky, because Windows presents it through a curve your display was never built to decode. Gloam puts the right curve back, per monitor.

## Quick start

1. Download [`GloamApp-win-Setup.exe`](https://github.com/Torashin/gloam/releases/latest/download/GloamApp-win-Setup.exe) and run it. Per-user install, no administrator prompt.
2. Right-click the Gloam icon in the system tray.
3. Pick **Gamma 2.2** for the monitor you want to fix.

That is the whole fix. Everything below is optional.

## What It Does

- Fixes the Windows SDR-in-HDR gamma mismatch with per-monitor Gamma 2.2, Gamma 2.4, or Windows Default modes.
- Restores corrections automatically on startup, display changes, resume, and driver or game ramp resets.
- Provides a perceptual night mode built on CAT16 chromatic adaptation, with fixed-time or sun-position schedules, a manual override, fades of up to 12 hours with separate colour-temperature and brightness targets, and an Ultra Night profile for maximum blue suppression.
- Adds per-game Game Lab profiles with calibrated shadow visibility, Reference, Competitive Clarity, Cinematic HDR, and spectral Night Ops intents, multi-display window targeting, and a Gameplay Lock that holds schedule-derived output steady during play.
- Offers an opt-in "Apply while the app is running, even without focus" setting under each profile's Advanced controls. Choose "One specific display" for apps such as MPV on a second monitor. Focused profiles take priority; otherwise the first matching running profile is used. Background app starts and exits are detected within about three seconds.
- Checks the Windows-visible game signal chain at launch, including SDR/HDR expectation, DXGI color space, output bit depth, HDR headroom, and measured-calibration status. The dashboard keeps a live receipt of the active intent and every finding.
- Auto-disables night mode for chosen applications while they are in the foreground, either on every monitor or only on the displays the application's window covers. Gamma correction and installed calibration profiles stay active.
- Supports SDR and HDR colorimeter calibration through ArgyllCMS, including native Windows MHC2 profile installation and verification.
- Remembers calibration setup per monitor, including target, preset, meter correction, display type, and window position.
- Updates silently in the background when installed with the setup package.
- Runs locally. No accounts, no telemetry.

## Install

These links always resolve to the current release:

Recommended:

- [`GloamApp-win-Setup.exe`](https://github.com/Torashin/gloam/releases/latest/download/GloamApp-win-Setup.exe)
- Per-user install, no administrator prompt.
- Self-contained.
- Bundles ArgyllCMS.
- Auto-updates silently on app exit or restart.

Portable:

- [`GloamApp-win-Portable.zip`](https://github.com/Torashin/gloam/releases/latest/download/GloamApp-win-Portable.zip)
- Extract and run `Gloam.exe`.
- Does not auto-update. Replace it with a newer zip to upgrade.

Release notes, checksums and older versions: https://github.com/Torashin/gloam/releases

If SmartScreen says "Windows protected your PC", click **More info** and **Run anyway**. This fork's installer is unsigned, so Windows shows the warning for every new release.

## Use

![Gloam's tray menu, showing per-monitor gamma modes](docs/media/tray-menu.png)

1. Launch Gloam. It appears in the system tray.
2. Right-click the tray icon.
3. Pick a gamma mode per monitor:
   - Gamma 2.2 for general PC use.
   - Gamma 2.4 for dark-room video or BT.1886-style viewing.
   - Windows Default to bypass correction.
4. Enable **Start with Windows** if you want corrections restored at login.
5. Open the dashboard for monitor status, night mode, calibration, and diagnostics.

Something not behaving? See [Troubleshooting](docs/troubleshooting.md).

![The Gloam dashboard: per-monitor status, night mode, and calibration state](docs/media/dashboard.png)

Hotkeys:

- `Win + Shift + F1`: Gamma 2.2 on the focused monitor.
- `Win + Shift + F2`: Gamma 2.4 on the focused monitor.
- `Win + Shift + F3`: Windows Default.
- `Win + Shift + F4`: Panic mode, clears gamma ramps immediately.
- `Win + Shift + N`: Toggle night mode.
- `Win + Shift + G`: Open or dismiss the dedicated Game Lab window for the active game.

## Night mode

![Gloam's night mode schedule editor](docs/media/night-mode.png)

Night mode warms the display on a schedule you set by fixed times or by sun position for your location. The shift is computed as a chromatic adaptation rather than a blue-channel cut, so neutrals stay neutral instead of going muddy, and each schedule row fades colour temperature and brightness together, over up to 12 hours. Fades follow a gentle S-curve in Kelvin: slow start, steady middle, soft landing. To reach your dimmest setting shortly before bed, start the evening row early with a long fade. Set the morning row to 6500 K and 100% brightness to fade back to daytime. Gloam writes each step in changes too small to see.

Ultra Night pushes further for maximum blue suppression, and can use a spectral sample of your own panel when you supply one.

## Game Lab

![Game Lab: per-game picture intents and the live session receipt](docs/media/game-lab.png)

1. Press `Win + Shift + G` from a game to open the compact Game Lab window. The dashboard section remains available for desktop setup.
2. The foreground game's executable is prefilled. Running-game choices refresh while the window is open.
3. Add the game and choose a picture intent. Competitive Clarity lifts the deepest shadows while protecting midtones; Cinematic HDR preserves PQ and checks the Windows signal; Night Ops uses Gloam's spectral renderer.
4. Edits save and apply automatically. Toggle **Profile enabled** to compare the profile with the calibrated baseline.
5. Leave **Gameplay Lock** enabled to hold schedule-derived color temperature steady during the session. The panic and manual night-mode hotkeys remain authoritative.
6. The active-session receipt lists the gamma, shadow treatment, night policy, target display, and signal findings that Gloam can verify.

The implementation and measurement boundaries are documented in [Game Lab design](docs/gamer-mode-design.md).

## Calibration

![A Gloam calibration report: measured before/after, per-patch error, and the uncertainty budget](docs/media/calibration-report.png)

Connect a supported colorimeter and choose **Calibrate Display** from the tray.

Recommended flow:

1. Warm up the display for at least 30 minutes.
2. Pick the monitor, display type, target, and calibration preset.
3. Use a matching `.ccss` or `.ccmx` correction for QD-OLED, wide-gamut LCD, and other non-standard panels. The setup dialog can search the DisplayCAL community database and download one directly.
4. Run calibration. Gloam bypasses existing corrections while measuring.
5. Review the report. Gloam applies the profile and re-measures through it automatically.

For HDR desktop calibration, use **HDR Desktop PQ (sRGB gamut)**. When a panel already measures close to target, prefer white-point-only correction over full gamut correction: correcting a panel that is already accurate reliably verifies worse, not better.

Every number in the report is measured through the installed profile, not predicted. The method, and what it does not claim, is written up in the [whitepaper](https://getgloam.org/whitepaper).

### Observer

The setup dialog has an **Observer** choice per monitor. CIE 1931 2° is the default, and calibrations with it behave exactly as before. On narrow-band displays such as QD-OLED and laser projectors, two colors that match in CIE 1931 can look different to a real viewer. A newer color-matching function, such as Shaw & Fairchild 1997 2° or CIE 2015 2°, predicts what a viewer sees more closely on those panels.

With another observer selected:

- The meter reads in that observer. Gloam passes it to `spotread` together with the `.ccss`, so a colorimeter needs a `.ccss` correction.
- Targets are worked out in that observer. D65 keeps its spectrum, so its xy changes (Shaw & Fairchild: 0.3076, 0.3267).
- The report gives Lab, ΔE, CCT and Duv in that observer and names it. The installed profile's name carries the observer too.
- The last observer used is remembered per monitor.

Gloam gets each observer's white points and blackbody locus from ArgyllCMS's `spec2cie` at runtime. No color-matching data is bundled in Gloam.

For HDR targets in a non-1931 observer, a primary the panel cannot reach is moved toward the panel's own pure subpixel, not toward white. An out-of-range blue then shows as the panel's deepest blue, slightly dimmer, rather than washed out. This uses the panel's EDID primaries.

### HDR brightness and highlights

HDR calibration has two optional settings in the setup dialog:

- **Brightness scale** (100%, 75%, 50%) multiplies every HDR brightness. At 50%, 1000-nit content shows at 500 nits, so content mastered brighter than the panel keeps more of its range.
- **Highlight roll-off** (off, 1000-nit content, 4000-nit content) compresses brightness above a knee so the content peak lands on the panel peak instead of clipping. It uses the BT.2390 curve.

When either is set, the profile tells Windows the brightest content it handles. Apps then pass highlights through instead of squeezing them to the panel's peak first.

OLED brightness limiting depends on how much of the screen is lit, so an HDR run starts with a **patch size** step. A small patch shows 200 nits with a live reading. Shrink it with the slider until the reading starts to fall, then widen it a step: that is the smallest patch the meter reads fully. The whole run then measures that patch on a black screen.

With a small patch, the brightness steps run past the panel's peak, up to 4000 nits requested. The profile stops at the lowest request that gets within 2% of the measured peak, uses that peak as the roll-off ceiling, and reports it to apps. **Skip** keeps the normal patch, and the steps stop near the peak Windows reports.

### Hardware validation

Gloam's calibration model is pinned by golden fixtures: real recorded measurement sets replayed through the live pipeline on every CI run, so a modeling change that would alter what the pipeline computes from real panel data fails the build.

- **Golden-fixture validated:** Gigabyte M27Q-P, MSI MAG271QPX28.
- **Expected to work, seeking validation data:** OLED, QD-OLED, wide-gamut LCD, mini-LED.

The second list is honest rather than modest. The code carries panel-specific handling for those classes, but no recorded fixture pins it. If you have one of those displays and a supported colorimeter, [contributing a golden fixture](docs/golden-fixture-contribution.md) is the single most valuable thing you can send us.

## Requirements

- Windows 10 or 11.
- HDR display for the main SDR-in-HDR gamma fix.
- No .NET runtime install required for official builds.
- Colorimeter optional. Calibration uses ArgyllCMS, which Gloam can download automatically.
- An ArgyllCMS installed with `winget install GraemeGill.ArgyllCMS` is found as well.

## Build From Source

```powershell
git clone https://github.com/halideworks/gloam.git
cd gloam
dotnet run --project src/Gloam
```

Package locally:

```powershell
.\package.ps1 -Version X.Y.Z
```

Headless checks:

```powershell
dotnet run --project src/Gloam.Cli -- check-lut 2.2 200 --algorithm perceptual --temp-k 2700 --json artifacts\cli-lut-check.json
dotnet run --project src/Gloam.Cli -- night 2200 --algorithm ultra --basis rec2020 --json -
```

Contributions are welcome. See [CONTRIBUTING.md](CONTRIBUTING.md).

## Files

- Settings, logs, reports, corrections: `%LOCALAPPDATA%\Gloam`
- Velopack install root: `%LOCALAPPDATA%\GloamApp`

Use **Export Diagnostics** from the tray when reporting issues.

## Changes in this fork

The base is upstream `halideworks/gloam` at commit `264b7e6` ("Apply SDR calibration through the Advanced Color list", 8 October 2026). Everything below is new relative to it. The upstream project and its history are by David Torcivia and Dylan Raga. This fork's additions were written with the help of Claude (Anthropic) and tested by hand on one display, a Samsung G80SH QD-OLED with an i1 Display Pro. They are not pinned by golden fixtures from other panels.

- **Selectable CIE observer per monitor.** CIE 1931 2° stays the default and behaves as before. Other choices: CIE 1964 10°, CIE 2015 2° and 10°, Stiles & Burch 1955 2°, Judd-Vos 1978 2° and Shaw & Fairchild 1997 2°. The observer goes to every `spotread` call with the `.ccss`, targets and reports are worked out in it, and the profile name carries it. White points and blackbody loci come from ArgyllCMS's `spec2cie` at runtime, so no colour-matching data is bundled. See [Observer](#observer).
- **Unreachable HDR primaries stay saturated.** In a non-1931 observer, a primary the panel cannot reach moves toward the panel's own pure subpixel, not toward white (`NativeGamutFit`).
- **HDR brightness scale and highlight roll-off.** A 100/75/50% brightness scale and BT.2390 roll-off for 1000- or 4000-nit content, with the profile header reporting the brightest content it handles. See [HDR brightness and highlights](#hdr-brightness-and-highlights).
- **Small-patch HDR runs.** A patch-size step at the start of an HDR run, so OLED brightness limiting does not dim the readings. The whole run uses that patch on a black surround, and the brightness steps continue to 4000 nits requested so the panel's real clip is found.
- **HDR LUT inversion in PQ signal.** Interpolating the inverse in linear nits crushed shadows (a 0.5-nit request landed at 0.055 nits). Two golden baselines were regenerated; only `HdrLutSamples` changed.
- **Patch centring.** The alignment target and measuring patch are centred on the whole screen and no longer move when measuring starts.
- **Scheduled night brightness and longer fades.** Each night schedule row has a brightness target as well as a temperature, and fades run up to 12 hours (the upstream limit is 120 minutes). Fade lengths over 120 minutes now survive a restart.
- **S-curve fades.** Colour and brightness fades follow a smoothstep curve in Kelvin instead of a straight line in mired, which dropped fast at the start and crawled at the end.
- **Open file location.** Calibration Profiles has a button that opens Explorer with the selected profile file highlighted.
- **Fork releases.** Updates come from this fork's releases. Builds are unsigned.
- **ArgyllCMS from winget.** Gloam finds installs under the winget package folders (`GraemeGill.ArgyllCMS_*`).

Known limits: the display-match tool and the command-line tools stay on CIE 1931, and a full-gamut HDR correction can push wide-gamut colours past the panel's primaries. Use white-point-only correction if gradients band.

## License

Gloam is MIT licensed.

ArgyllCMS is AGPL v3. Gloam invokes ArgyllCMS tools as separate processes and does not link against AGPL code. See `THIRD_PARTY_NOTICES.txt`.

## Credits

Gloam began as a fork of Dylan Raga's [win11hdr-srgb-to-gamma2.2-icm](https://github.com/dylanraga/win11hdr-srgb-to-gamma2.2-icm) and retains his identification of the Windows SDR-in-HDR sRGB-to-gamma correction, the insight the whole application is built around. Gloam has since grown into a different program, but it started there, and that diagnosis was the hard part.

- [ArgyllCMS](https://www.argyllcms.com/), by Graeme Gill: the measurement and profiling tools Gloam drives for every calibration.
- [MHC2Gen](https://github.com/dantmnf/MHC2), by dantmnf: the reference for Windows MHC2 profile generation.

Formerly HDR Gamma Controller.

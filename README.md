# Kitbar (working name)

A free, open-source Windows toolkit in one tray icon. Install only the features you use. Local-first: no account, no telemetry.
Inspired by the macOS app [Vorssaint](https://github.com/vorssaint/vorssaint-utils); not affiliated with it.

## Features available now
| Feature | Default shortcut |
|---|---|
| Clipboard history (search, pins, images, files) | Ctrl+Alt+V |
| Paste as plain text | Ctrl+Alt+Shift+V |
| Clean URL (strips tracking from copied links) | automatic |
| Text snippets (`;date`, `;shrug`, your own) | type the trigger |
| Mute all microphones (red dot on tray icon) | Ctrl+Alt+M |
| Output switcher | Ctrl+Alt+O |
| Keep awake (timer, tray badge) | Ctrl+Alt+A |
| Quit protection (hold Alt+F4 / Ctrl+Q) | off by default |
| Quick toggles (dark mode, desktop icons, Recycle Bin, lock, sleep, restart Explorer) | panel |
| Scratchpad (autosaved notes in tabs) | Ctrl+Alt+N |
| Kill process / Port manager | panel |
| Command Bar: apps, windows, feature actions, clipboard, snippets, math, unit conversion, `:emoji`, web search | Ctrl+Alt+Space |
| Window layout: snap ½ → ⅓ → ⅔, corners, center, almost-maximize, undo | Ctrl+Alt+Win + arrows / U I J K / Enter / M / C / Backspace |
| Alt+drag to move, Alt+right-drag to resize any window | off by default (Window layout settings) |
| Volume mixer (per-app volume, pin apps) | panel |
| Device priority (preferred speakers/mic auto-selected when plugged in) | automatic |
| Displays: brightness for laptop + DDC/CI monitors, extra dimming overlay | Ctrl+Alt+PageUp / PageDown |
| System monitor: CPU, GPU, memory, network, disks, battery, USB devices; tray numbers; alerts | panel |
| Mouse: sideways scroll, smooth scrolling, button/tilt shortcuts, focus follows mouse | off by default |
| Mouse acceleration toggle | Quick toggles |

Every shortcut can be changed in Settings. The roadmap is in [docs/PLAN.md](docs/PLAN.md).

## Build (from WSL, using the Windows .NET 10 SDK)
```sh
./build.sh build     # compile everything
./build.sh test      # unit tests (Kitbar.Core)
./build.sh publish   # Release build in C:\Users\<you>\dev\kitbar\artifacts\publish
tools/smoke.sh       # run the Debug build in portable mode (settings stay in kitbar-smoke\data)
```
On Windows directly: `dotnet build Kitbar.slnx`, then run `src\Kitbar.App\bin\Debug\net10.0-windows10.0.19041.0\Kitbar.exe`.

App flags: `--background` (no startup notice), `--panel`, `--settings`, `--diagnose` (checks system APIs, writes to the log).

Note: with a non-US keyboard layout, Ctrl+Alt+letter shortcuts can clash with AltGr characters (e.g. AltGr+C = ć). Change them in Settings.

## Settings
`%APPDATA%\Kitbar\settings.json`. Put an empty `portable.txt` next to `Kitbar.exe` to keep everything in a `data` folder beside the app. Export/import from Settings → General.

## Layout
- `src/Kitbar.Core` — platform-free logic with unit tests (catalog, settings, URL cleaner, snippets, clipboard model, port tables)
- `src/Kitbar.App` — WPF tray app: `Services/` (hotkeys, keyboard hook, clipboard listener, input), `Hosting/` (feature modules), `Features/<group>/` (one module per feature), `UI/`
- `tests/Kitbar.Tests` — xUnit

## License
GPL-3.0-or-later.

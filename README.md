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

## Settings
`%APPDATA%\Kitbar\settings.json`. Put an empty `portable.txt` next to `Kitbar.exe` to keep everything in a `data` folder beside the app. Export/import from Settings → General.

## Layout
- `src/Kitbar.Core` — platform-free logic with unit tests (catalog, settings, URL cleaner, snippets, clipboard model, port tables)
- `src/Kitbar.App` — WPF tray app: `Services/` (hotkeys, keyboard hook, clipboard listener, input), `Hosting/` (feature modules), `Features/<group>/` (one module per feature), `UI/`
- `tests/Kitbar.Tests` — xUnit

## License
GPL-3.0-or-later.

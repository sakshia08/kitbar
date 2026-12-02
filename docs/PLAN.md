# Windows port of Vorssaint — Plan

Source studied: https://github.com/vorssaint/vorssaint-utils (Swift, ~476k lines, 1,015 files, GPL-3.0-or-later, macOS 14+ Apple silicon only).

## Ground rules from upstream
- **License:** GPL-3.0-or-later. Our port follows the same license (we study their logic; anything derived must stay GPL).
- **Name:** TRADEMARKS.md forbids using the Vorssaint name/logo/icon for forks. We need our own name and icon. Working codename until decided: **Kitbar**.
- **Same philosophy:** one tray icon, install only the modules you use, local-first, no account, no telemetry.

## Stack (decision)
- **C# / .NET 10 / WPF**, single tray app. Why: first-class access to Win32 hooks, Core Audio, WinRT (media, OCR, screen capture) and transparent always-on-top overlay windows. Electron/Tauri = heavy or awkward for hooks; WinUI 3 = painful overlays + unpackaged deploy.
- Libs: NAudio (Core Audio), LibreHardwareMonitorLib (sensors), WPF-UI (Fluent/Mica look), ffmpeg (media tools/recording export).
- Projects: `Kitbar.Core` (cross-platform logic + unit tests), `Kitbar.App` (WPF + Win32/WinRT), `Kitbar.Tests` (xUnit).
- Packaging: portable zip + MSIX/sparse package (package identity is needed for notifications listener and some WinRT APIs).

## Legend
- **Port** — build as-is for Windows · **Rework** — same goal, Windows-specific design · **Skip** — not needed on Windows (reason given)

## Upstream features (75; 5 removed by user on 2026-12-01: invert scrolling, extra click filter, key debounce, super key, fan control)

### Windows & Dock
| Feature | What it does | Windows |
|---|---|---|
| App switcher | Switch apps/windows with live previews and search | Rework: searchable Alt+Tab replacement (Win has previews, no search/filters) |
| Dock Preview | Window previews when hovering Dock icons | Skip: taskbar thumbnails are built in |
| Dock clicks | Click Dock icon to minimize/cycle windows | Skip: taskbar already does this |
| Maximize windows | Green button maximizes instead of fullscreen Space | Skip: Windows maximize already works this way |
| Window layout | Snap windows via shortcuts, edges, modifier-drag | Rework: add what Snap lacks — 1/3↔2/3 cycling, Alt+drag move/resize, restore positions |
| Quit on close | Quit app when its last window closes | Skip: Windows apps already do this |
| Fixed Space order | Stop macOS reordering Spaces | Skip: Windows virtual desktops never reorder |

### Mouse & keyboard
| Feature | What it does | Windows |
|---|---|---|
| Invert scrolling | Flip mouse wheel direction (not trackpad) | **Removed** (user decision) |
| Scroll sideways w/ key | Hold a key → vertical wheel scrolls horizontally | Port (Shift works in some apps only) |
| Focus follows mouse | Focus window under pointer after a delay | Port (wraps hidden X-Mouse setting + delay) |
| Smooth scrolling | Animated, glide-y wheel scrolling | Port |
| Linear scrolling | Every notch scrolls the same distance | Skip: Windows never accelerates the wheel, it is already linear |
| Disable mouse acceleration | Turn off pointer acceleration, restore on quit | Rework: one quick toggle for "Enhance pointer precision" |
| Side buttons | Back/Forward buttons work in apps | Skip: native on Windows |
| Mouse button shortcuts | Extra buttons / side wheel → key combos | Port |
| Trackpad middle click | 3-finger press = middle click | Skip: built into Precision Touchpad settings |
| Extra click filter | Ignore double-clicks from worn buttons | **Removed** (user decision) |
| Key debounce | Ignore chattering repeated keystrokes | **Removed** (user decision) |
| Text snippets | Short triggers expand to text with variables | Port |
| Super key | Caps Lock/right modifier → multi-modifier "hyper" key | **Removed** (user decision) |
| Quit & close protection | Hold/double-press to confirm ⌘Q/⌘W | Port as Alt+F4 / Ctrl+W / Ctrl+Q protection |

### Clipboard & files
| Feature | What it does | Windows |
|---|---|---|
| Clipboard history | Searchable text/image/file history, pins | Port (Win+V has no search, 25-item cap, no files) |
| Paste as plain text | Paste without formatting | Port |
| Cut & paste (Finder) | ⌘X/⌘V for files | Skip: Explorer has it |
| Rename shortcut | F2 to rename in Finder | Skip: Explorer has it |
| Shelf | Temporary drop zone for files/text/links | Port |
| Clean URL | Strip tracking params from copied links | Port |
| Disk image installer | Install app from .dmg and clean up | Skip: no .dmg on Windows (see winget below) |

### Sound
| Feature | What it does | Windows |
|---|---|---|
| Volume mixer | Per-app volume, pin/reorder, boost >100% | Port (boost >100% is limited — see Limits) |
| Output switcher | Cycle audio outputs with a shortcut | Port |
| Audio device priority | Auto-pick preferred devices when plugged in | Port (Windows often grabs the wrong device) |
| Mute microphone | Global mic mute + tray indicator | Port |
| Music app blocker | Stop Apple Music opening on media keys | Skip: Mac-only annoyance |

### Energy & display
| Feature | What it does | Windows |
|---|---|---|
| Keep awake | Keep PC awake on demand/timer/when apps run | Port |
| Displays | Per-monitor brightness, hardware (DDC/CI) + software dim | Port |
| Extra brightness | XDR HDR headroom boost | Skip: Apple XDR hardware only |
| Bluetooth on sleep | BT off during sleep, back on wake | Port (low priority) |

### Tools
| Feature | What it does | Windows |
|---|---|---|
| Quick panel | Floating palette of favorite tools | Port |
| Quick toggles | One-click dark mode, hide icons, empty trash, lock… | Port (+ Windows toggles) |
| Quit apps | List open apps, quit one/all/all-but-front | Port |
| Color picker | Pick any on-screen color (HEX/RGB/HSL) | Port |
| Copy text from screen | Offline OCR + QR reading | Port (Windows.Media.Ocr) |
| Cleaning Mode | Lock keyboard/screen to wipe it | Port |
| Media | Compress video/images, make GIFs | Port (ffmpeg) |
| Cleaner | Clear caches/junk | Port (temp, browser caches, Windows Update leftovers) |
| Uninstaller | Remove apps + leftovers | Port (registry + AppData leftovers) |
| Homebrew | Manage Homebrew packages | Rework → winget manager |
| App updates | Find/install app updates | Rework → `winget upgrade` + Store |
| Screenshot | Capture + annotate, pin, share | Port |
| Screen recording | Record + trim, zoom, blur, GIF | Port (Windows.Graphics.Capture) |
| Camera preview | Floating camera mirror | Port |
| Radial menu | Wheel of actions around pointer | Port |
| Scratchpad | Floating autosaved notes, Markdown | Port |
| Command Bar | One search field for apps, files, clipboard, calc, actions | Port |
| Wallpaper | Pick wallpaper quickly | Port (low priority) |
| Kill Process | Search/force-kill processes and trees | Port |
| Port Manager | See listening ports, kill owners | Port (+ WSL/Docker awareness) |

### Dynamic Island (optional) — confirmed by user
| Feature | What it does | Windows |
|---|---|---|
| Dynamic Island | Pill at top of screen with music/tools | Rework: floating top-center "Island" on any/all monitors (no notch) |
| Calendar | Month view + upcoming events | Rework: ICS / Outlook.com / Google |
| Notifications | Mirror system notifications | Port (needs package identity) |
| Gestures | Scroll to open, swipe tracks | Port |
| Timer | Timers, stopwatch, focus sessions | Port |
| Accessory alerts | BT device battery + 20% warning | Port |
| Lyrics | Lyrics of current song | Port |
| Up next | Upcoming songs from player | Partial (Windows media API doesn't expose queue) |
| Live equalizer bars | Bars react to audio | Port (loopback capture) |
| Downloads | Files arriving in a folder | Port |
| AI Agents | Claude/Codex/OpenCode/Copilot usage + live work | Port (same files under %USERPROFILE%) |
| Watch | Turn part of a window into a live activity w/ alerts | Port |
| Companion | Little mascot reacting to events | Port (low priority) |

### System monitor
| Feature | What it does | Windows |
|---|---|---|
| CPU | Usage + temperature | Port (temp needs admin) |
| GPU | Usage + temperature | Port |
| Memory | Usage + pressure | Port |
| Network | Speed, totals, IP, speed test | Port |
| Disks | Space + activity | Port |
| Power | Battery, health, charge rate | Port |
| Connected Devices | Count of USB peripherals | Port |
| Fan Control | Manual/curve fan speed | **Removed** (user decision) |
| Tray readouts + alerts | Live numbers in tray; high temp/low disk alerts | Port |

## New for Windows
- **winget manager + app updates** — search/install/upgrade everything from one list (replaces Homebrew/DMG).
- **Startup manager** — enable/disable startup apps, see boot impact.
- **Always-on-top / transparency per window** — pin any window with a shortcut.
- **Browser picker** — choose which browser/profile opens each link, with rules (top upstream request).
- **Island on every monitor** (upstream request).
- **Instant virtual desktop switching** without animation (upstream request).
- **Break reminders ("Eye guard")** — scheduled breaks that actually block the screen (upstream request).
- **Power plan / Windows quick toggles** — power mode, Night light, hotspot, mic privacy, hide desktop icons, restart Explorer.
- **Hosts file + env var editor** — dev quality-of-life.
- **Portable mode + settings in a folder/dotfiles** (upstream request).
- **Plugin API** — drop-in modules (upstream request).
- **Battery charge limit** — on laptops whose vendor exposes it (Dell/Lenovo/ASUS).

## Upstream limits we can fix
- Apple silicon + macOS 14 only → we target Windows 10 22H2+ and Windows 11, x64 **and ARM64**.
- Island only on notch/main screen → any or all monitors.
- Settings locked in macOS defaults → plain JSON, portable mode, export/import.
- No plugins → plugin API.
- Several feature requests open for months (browser picker, eye guard, instant desktops, equalizer) → built in.

## Windows limits (honest list)
- **Volume boost >100%:** Windows caps per-app volume at 100% without a virtual audio driver.
- **CPU temps:** need admin + a hardware driver.
- **Hooks vs admin apps:** keyboard/mouse features can't act on elevated windows unless we run elevated (optional "run as admin" mode).
- **Notifications mirror + some WinRT APIs:** need MSIX/sparse package identity.
- **Unsigned builds:** SmartScreen warning until we buy a code-signing cert.
- **Up next:** Windows media API has no queue, so only some players supported.

## Build phases

Status (2026-12-01): **Phases 0–5 done** (phase 5 also brought Quit apps, Cleaning mode and Wallpaper). Island notifications wait for an MSIX/packaged build (Windows only shares notifications with packaged apps); "Up next" isn't possible (Windows doesn't expose player queues). Phase 3 note: screen recording and video tools use FFmpeg, installed on request via winget. Phase 2 note: CPU/GPU temperatures need admin + a sensor driver, deferred.

0. **Foundation** — tray icon + flyout panel, Features hub (install/uninstall modules), JSON settings (portable/export), global hotkeys, shared keyboard/mouse hook, start at login, logging, single instance.
1. **Quick wins** — Keep awake, Clean URL, Paste plain text, Clipboard history, Text snippets, Mic mute, Output switcher, Quit protection, Kill process, Port manager, Quick toggles, Scratchpad.
2. **Power user** — Volume mixer, Device priority, System monitor + tray readouts + alerts, Displays, Window layout, Command Bar, mouse suite.
3. **Capture** — Screenshot + annotate, Screen recording + editor, OCR/QR, Color picker, Camera preview, Media tools, Shelf, Radial menu, Quick panel.
4. **Island** — pill + music/lyrics, timer, calendar, downloads, accessories, AI agents, Watch, notifications, companion.
5. **App management** — winget manager, App updates, Uninstaller, Cleaner, Startup manager.
6. **Windows extras** — browser picker, eye guard, instant desktops, always-on-top, plugin API, charge limit.

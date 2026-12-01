# Foundation + Quick Wins Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A working Windows tray app ("Kitbar", codename) with a module system and the first batch of features.

**Architecture:** `Kitbar.Core` (net10.0, no Windows deps) holds logic that unit tests cover: feature catalog, settings store, URL cleaner, snippet engine, clipboard history model. `Kitbar.App` (net10.0-windows, WPF + WinForms NotifyIcon) holds Win32/Core Audio interop, shared services (hotkeys, keyboard hook, clipboard listener) and one folder per feature module. Each module implements `IFeatureModule` and is started/stopped by `FeatureHost` according to the installed set in settings.

**Tech Stack:** C# 14 / .NET 10, WPF (built-in Fluent `ThemeMode`), xUnit, NAudio.Wasapi (Core Audio). Built with Windows `dotnet.exe` from WSL via `build.sh` (rsync → `C:\Users\Sakshi\dev\kitbar`).

**Spec:** `docs/PLAN.md` (phases 0 and 1)

## Global Constraints
- Never use the name/logo "Vorssaint"; product name comes from `AppInfo.Name` only (rename = one constant + project names).
- License GPL-3.0-or-later; SPDX header on every source file.
- Local-first: no network calls in this batch.
- Removed features (do not build): invert scrolling, extra click filter, key debounce, super key, fan control.
- Settings: `%APPDATA%\Kitbar\settings.json`; portable mode when `portable.txt` sits next to the exe → `<exe dir>\data\settings.json`.

## Review Focus
- Corrupt/empty settings.json → app starts with defaults and backs the bad file up (test in Task 2).
- URL with no query, fragments, non-http text, or only tracking params → returns sensible URL, never throws (Task 3 tests).
- Snippet trigger typed inside a longer word / with backspace → no false expansion; backspace edits buffer (Task 4 tests).
- Clipboard duplicates and pinned items beyond max count → dedupe moves to top, pins never evicted (Task 5 tests).
- A module throwing in Start → host logs, marks it failed, other modules keep running (Task 6, manual + log check).

---

### Task 1: Solution scaffold + build script
**Files:** `Kitbar.sln`, `src/Kitbar.Core/Kitbar.Core.csproj`, `src/Kitbar.App/Kitbar.App.csproj`, `tests/Kitbar.Tests/Kitbar.Tests.csproj`, `build.sh`, `LICENSE`, `.gitignore`, `README.md`
- [ ] `build.sh [build|test|run|publish]` rsyncs repo to `C:\Users\Sakshi\dev\kitbar` and runs `dotnet.exe` there.
- [ ] Verify: `./build.sh test` → 0 tests, build succeeded.

### Task 2: Feature catalog + settings store (Core)
**Interfaces (produces):**
- `enum FeatureGroup { WindowsDock, MouseKeyboard, ClipboardFiles, Sound, EnergyDisplay, Tools, Island, Monitor }`
- `record FeatureDescriptor(string Id, FeatureGroup Group, string Name, string Summary, bool Available)` — `Available=false` = planned, shown as "coming soon".
- `static class FeatureCatalog { IReadOnlyList<FeatureDescriptor> All; FeatureDescriptor? Find(string id); }`
- `class SettingsStore(string path)`: `T Section<T>(string key) where T: class, new()`, `void Save()`, `ISet<string> Installed`, `bool IsInstalled(id)`, `void SetInstalled(id,bool)`, `string Export()`, `void Import(string json)`, `static string DefaultPath(string exeDir)`.
- Tests: round-trip a section; missing file → defaults; corrupt file → defaults + `settings.json.bad` exists; Installed persists; portable path chosen when `portable.txt` present.

### Task 3: URL cleaner (Core)
- `static class UrlCleaner { bool TryClean(string text, out string cleaned); }` — only acts when the whole trimmed text is one http(s) URL; strips `utm_*`, `fbclid`, `gclid`, `dclid`, `msclkid`, `mc_cid`, `mc_eid`, `igshid`, `si` (youtube/spotify), `ref_src`, `_hsenc`, `_hsmi`, `yclid`, `twclid`, `ttclid`, `spm`; keeps fragment; drops `?` when empty.
- Tests: `https://a.com/x?utm_source=t&id=5#f` → `https://a.com/x?id=5#f`; `https://a.com/?fbclid=1` → `https://a.com/`; plain text → false; URL without tracking → false.

### Task 4: Snippet engine (Core)
- `record Snippet(string Trigger, string Expansion)`; `class SnippetEngine(Func<string> clipboard, Func<DateTime> now)`: `void SetSnippets(IEnumerable<Snippet>)`, `SnippetMatch? OnChar(char c)`, `void OnBackspace()`, `void Reset()`; `record SnippetMatch(int Backspaces, string Text)`.
- Variables: `{date}` (yyyy-MM-dd), `{time}` (HH:mm), `{clipboard}`.
- Tests: `;sig` typed → match with Backspaces=4; `x;sig` matches (triggers start with a symbol by convention, matching is suffix-based); backspace removes last buffered char; Reset clears; longest trigger wins.

### Task 5: Clipboard history model (Core)
- `record ClipEntry(string Id, ClipKind Kind, string Text, DateTime At, bool Pinned)`; `enum ClipKind { Text, Image, Files }`
- `class ClipboardHistoryModel(int max)`: `void Add(ClipKind, string text)` (dedupe → move to top), `IReadOnlyList<ClipEntry> Items` (pinned first, then newest), `void TogglePin(id)`, `void Remove(id)`, `void ClearUnpinned()`, `IEnumerable<ClipEntry> Search(string q)`.
- Tests per Review Focus.

### Task 6: App shell
**Files:** `App.xaml(.cs)`, `AppInfo.cs`, `Interop/Native.cs`, `Services/{HotkeyService,KeyboardHook,ClipboardMonitor,InputSender,Log,StartupRegistration}.cs`, `Hosting/{IFeatureModule,FeatureContext,FeatureHost}.cs`, `UI/{TrayIcon,PanelWindow,SettingsWindow}.cs`
- `interface IFeatureModule { string Id; void Start(FeatureContext ctx); void Stop(); FrameworkElement? CreateTile(); FrameworkElement? CreateSettings(); }`
- Single instance (named mutex), tray left-click → panel near tray, right-click → menu (Panel, Settings, Quit). Settings window: Features hub (by group, toggle installs, coming-soon items disabled), General (start at login, open settings folder, export/import).
- Verify: `./build.sh run` → process alive after 5s, log shows modules started.

### Task 7: Modules (one folder each under `src/Kitbar.App/Features/`)
Keep awake (`SetThreadExecutionState`, timer presets) · Clean URL (auto on copy + hotkey) · Paste as plain text (Ctrl+Shift+Alt+V) · Clipboard history (Ctrl+Shift+V popup, search, pins) · Text snippets (hook + `SendInput`) · Mic mute (Ctrl+Shift+M, all capture endpoints, tray badge) · Output switcher (Ctrl+Alt+O, cycle via IPolicyConfig) · Quit protection (hold Alt+F4) · Kill process + Port manager (one window, `GetExtendedTcpTable`) · Quick toggles (dark mode, hide desktop icons, empty Recycle Bin, lock, restart Explorer) · Scratchpad (tabs, autosave).
- Verify each by build + launch smoke test; logic covered by Tasks 2–5 tests.

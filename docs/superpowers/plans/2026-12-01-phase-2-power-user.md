# Phase 2 (Power user) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans. Steps use checkbox (`- [ ]`) syntax.

**Goal:** Volume mixer, device priority, system monitor (7 metrics + tray readouts + alerts), displays, window layout, Command Bar, mouse suite.

**Architecture:** Same module system as phase 1. New shared services: `InputHookThread` (keyboard + mouse low-level hooks on a dedicated thread so UI work can never lag the system pointer), `MouseHook`. Pure math in Kitbar.Core with tests: `LayoutMath`, `DevicePriority`, `CpuMath`/`History`/`SustainedThreshold`/`Units`, Command Bar `Calculator`/`UnitConverter`/`FuzzyMatcher`/`EmojiCatalog`.

**Tech Stack:** .NET 10 WPF, NAudio.Wasapi (sessions, endpoint notifications), System.Management (WMI: battery, internal brightness, USB devices), PDH (GPU, disk), dxva2 (DDC/CI).

**Spec:** `docs/PLAN.md` phase 2.

## Global Constraints
- Same as phase 1 (GPL header, no Vorssaint branding, local-first, removed features stay removed).
- **Linear scrolling is dropped**: Windows does not accelerate the mouse wheel, so it is already linear.
- Hook callbacks run off the UI thread: never touch WPF objects or DispatcherTimers from them; dispatch.
- Only one mouse handler may consume a given event (first subscriber that returns true wins).
- No user git commits/pushes (user does git).

## Review Focus
- Hook handler throws → event passes through, hook stays installed (KeyboardHook/MouseHook try/catch).
- Wheel events from precision touchpads (delta not a multiple of 120) → never smoothed.
- Alt+drag on a maximized window → restored first, then moved; Alt release must not open the app's menu (mask key).
- DDC/CI monitor that doesn't answer → slider disabled with "not supported", software dimming still works.
- Device priority must not fight the user: only acts on device add/remove/state change, never on a manual default change.

## Tasks
1. Core math + tests (DevicePriority, LayoutMath, MonitorMath) — `tests/Kitbar.Tests/Phase2CoreTests.cs`.
2. Command Bar core + tests (delegated) — `src/Kitbar.Core/Commands/*`.
3. `InputHookThread`, move `KeyboardHook` onto it, add `MouseHook`; make snippets/quit-protection handlers thread-safe.
4. Mouse suite: Sideways scroll, Smooth scrolling, Mouse button shortcuts, Focus follows mouse (SPI_SETACTIVEWINDOWTRACKING, restored on stop); shared "apps to leave alone".
5. Window layout: shortcuts (½→⅓→⅔ cycling, corners, maximize, almost maximize, center, restore, next/prev display), gaps, Alt+drag move, Alt+right-drag resize.
6. Sound: Volume mixer (sessions grouped by app, pin, master), Device priority (endpoint notifications, ordered lists).
7. System monitor: CPU, GPU, Memory, Network, Disks, Power, Connected devices; sparkline tiles; optional tray readout icons; alerts via notifications.
8. Displays: DDC/CI + internal (WMI) brightness, software dim overlay, brightness shortcuts.
9. Command Bar window: apps (Start menu), open windows, feature commands, clipboard history, snippets, calculator, units, emoji, web search.
10. Quick toggles: pointer precision (mouse acceleration) toggle. Update catalog + docs. Build, test, smoke + `--diagnose`.

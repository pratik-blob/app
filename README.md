# Worklog Desktop (Lightweight Standalone Windows App)

**Worklog Desktop** is an ultra-lightweight (~100 KB single `.exe`), zero-dependency Windows desktop application for tracking daily app opens, tab switches, active time, extra/overtime hours, idle/breaks, mouse clicks, keystroke counts, streaks, and boot-to-shutdown timelines.

## Tech Stack (Why It's So Lightweight)

| Layer | Technology | Why |
| --- | --- | --- |
| **Core & Native Hooks** | **C# (.NET Framework 4.x)** | Built into every Windows 10/11 PC — zero external runtimes, ~15 MB RAM, compiles to one tiny `.exe` with `csc.exe` |
| **OS Integration** | **Win32 P/Invoke (`user32.dll`, `kernel32.dll`)** | Accurate `GetForegroundWindow`, `GetLastInputInfo`, `GetTickCount64` boot time, `WH_MOUSE_LL`, `WH_KEYBOARD_LL`, UWP child PID resolution |
| **Embedded Server** | **C# `TcpListener` (`127.0.0.1`)** | Zero-admin local HTTP server powering live `/api/data`, `/api/config`, `/api/export.csv`, `/api/obsidian` |
| **Visual UI** | **Embedded HTML5 + SVG + Vanilla JS** | Zero frameworks/CDN — baked straight into `WorklogDesktop.exe` as a manifest resource; launches cleanly via Edge App Mode (`--app=`) |
| **Optional Sync** | **Pure C# Obsidian Exporter** | Generates Obsidian Markdown + inline `<svg>` heatmaps without needing Node.js or Python |

## Features

- **52-Week GitHub Contribution Heatmap** & **Monthly Color Streak Calendar**
- **Extra / Overtime Tracking** against customizable daily goal hours
- **Boot-to-Shutdown Visual Timeline** + Lock/Unlock & Sleep/Wake events
- **App Opens, Focus Switches, Screens/Browser Tabs, Clicks & Keystroke Counts** (counts only, never typed text)
- **In-App Settings & Export Tab:** Change goal hours, idle timeout, heatmap theme, privacy filters, Windows autostart, CSV download, and optional Obsidian vault sync
- **100% Local & Private:** Data saved in `%LOCALAPPDATA%\WorklogDesktop\data`

## Folder Structure

```text
desktop-app/
├── src/
│   ├── Program.cs           # Entry point, single-instance mutex, CLI flags (--minimized, --once, --data-dir)
│   ├── Models.cs            # Config, DailySummary, AppStats, WindowStats, HourBucket, TimelineEntry
│   ├── NativeWin32.cs       # Win32 APIs (foreground window, input hooks, idle, uptime)
│   ├── StorageService.cs    # Thread-safe JSON/JSONL persistence, streak math, CSV export
│   ├── ObsidianExporter.cs  # Optional Obsidian Markdown + SVG generator
│   ├── TrackerEngine.cs     # Polling, idle detection, midnight rollover, lifecycle events
│   ├── LocalWebServer.cs    # Embedded localhost HTTP API + dashboard server
│   ├── DashboardAsset.cs    # Loads embedded dashboard.html resource
│   ├── dashboard.html       # Full 5-tab interactive UI (Overview, Daily, Monthly, Explorer, Settings)
│   └── MainForm.cs          # Native WinForms Control Center + System Tray
├── build.ps1                # Builds build/WorklogDesktop.exe + dist/WorklogDesktop-win-x64.zip
├── run.bat                  # Runs build/WorklogDesktop.exe
├── Install.bat              # Installs to %LOCALAPPDATA%\WorklogDesktop with Desktop & Startup shortcuts
├── Uninstall.bat            # Removes app & shortcuts (keeps user data)
├── DEPLOY.md                # Free deployment guide (GitHub Releases & automated CI)
└── .github/workflows/release.yml
```

## Quick Start

1. Build (optional if already built):
   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
   ```
2. Run directly: double-click `run.bat` (or `build\WorklogDesktop.exe`).
3. Install for daily autostart: double-click `Install.bat`.

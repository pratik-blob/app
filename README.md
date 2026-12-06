# Worklog Desktop (Lightweight Standalone Windows App)

**Worklog Desktop** is an ultra-lightweight (~150 KB single `.exe`), zero-dependency Windows desktop application for tracking daily app opens, tab switches, active & offline time, extra/overtime hours, daily notes, Clockify focus sessions, meeting & unread Teams/Slack alerts, streaks, and boot-to-shutdown timelines.

## Tech Stack

| Layer | Technology | Why |
| --- | --- | --- |
| **Core & Native Hooks** | **C# (.NET Framework 4.x)** | Built into every Windows 10/11 PC — zero external runtimes, tiny single `.exe` |
| **OS Integration** | **Win32 P/Invoke (`user32.dll`, `kernel32.dll`)** | `GetForegroundWindow`, `GetLastInputInfo`, `GetTickCount64`, `WH_MOUSE_LL`, `WH_KEYBOARD_LL` |
| **Embedded Server** | **C# `TcpListener` (`127.0.0.1`)** | Zero-admin local HTTP server powering live `/api/data`, `/api/notes`, `/api/offline`, `/api/meetings`, `/api/timer/*`, `/api/update/*` |
| **Visual UI** | **Embedded HTML5 + SVG + Vanilla JS** | Apple/Nothing/Anime Bento UI baked into `WorklogDesktop.exe` |
| **Auto-Updater** | **GitHub Releases API + Inno Setup** | Checks for newer releases and installs updates automatically with 1 click |

## Quick Start

1. Build: `powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1`
2. Run directly: double-click `run.bat` (or `build\WorklogDesktop.exe`)
3. Install for daily autostart: double-click `Install.bat` (or `dist\WorklogDesktop-Setup.exe`)

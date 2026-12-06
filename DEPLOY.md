# Free Deployment & Windows Distribution Setup

This repository (`https://github.com/pratik-blob/app`) is configured for **100% free hosting & Windows distribution** using **GitHub Releases** + **GitHub Pages**.

## What Gets Built Automatically (Free)

1. **GitHub Releases (`.github/workflows/release.yml`):**
   - Triggers whenever you push a version tag (`v1.0.0`, `v1.0.1`, etc.) or run it manually in the **Actions** tab.
   - Compiles & publishes three downloadable Windows artifacts:
     - `WorklogDesktop-Setup.exe` — Full Inno Setup Windows Installer (installs to `%LOCALAPPDATA%\WorklogDesktop`, creates Desktop/Start Menu/Startup shortcuts, registers clean Windows Apps & Features uninstaller, no admin required).
     - `WorklogDesktop-win-x64.zip` — Portable ZIP with `WorklogDesktop.exe` + `Install.bat` + `Uninstall.bat`.
     - `WorklogDesktop.exe` — Single standalone executable (~111 KB).

2. **GitHub Pages Download Website (`.github/workflows/pages.yml`):**
   - Serves `docs/index.html` and `docs/install.ps1` at **`https://pratik-blob.github.io/app/`**.
   - Includes a **1-line PowerShell installer**:
     ```powershell
     irm https://pratik-blob.github.io/app/install.ps1 | iex
     ```

## One-Time GitHub Settings Check (2 Clicks)

1. Open **`https://github.com/pratik-blob/app/settings/pages`**.
2. Under **Build and deployment → Source**, choose **GitHub Actions**.
   - Once enabled, `https://pratik-blob.github.io/app/` goes live automatically!

## Releasing a New Version

```powershell
git add .
git commit -m "Release v1.0.1"
git push origin main
git tag v1.0.1
git push origin v1.0.1
```

# Free Deployment Guide — Worklog Desktop

Because **Worklog Desktop** compiles to a single standalone `.exe` (~100 KB) using Windows' built-in .NET Framework 4.x, you can distribute it **100% free** with zero server costs.

## Option 1: GitHub Releases (Free & Automated)

1. Push this repository to **GitHub** (`https://github.com/pratik-blob/app`).
2. Create and push a version tag:
   ```bash
   git tag v1.0.0
   git push origin v1.0.0
   ```
3. GitHub Actions (`windows-latest` runner, free for public repos) will automatically compile `WorklogDesktop.exe`, bundle `WorklogDesktop-win-x64.zip`, and publish a public **GitHub Release** download page!

## Option 2: Direct Manual Upload (Zero Setup)

1. Run `build.ps1` locally.
2. Upload **`dist/WorklogDesktop-win-x64.zip`** (or **`build/WorklogDesktop.exe`**) to:
   - **GitHub Releases** (create release → drag & drop `WorklogDesktop-win-x64.zip`)
   - **SourceForge / Itch.io / Google Drive**
3. Users simply download, unzip, and run **`Install.bat`** (or double-click **`WorklogDesktop.exe`** directly—no Node.js, Python, or admin rights needed!).

## Option 3: Free Landing Page Website (GitHub Pages / Cloudflare Pages)

If you want a public website where users click **"Download for Windows (Free)"**:
1. Host a static download page on **GitHub Pages**, **Cloudflare Pages**, or **Netlify** (all free).
2. Point the Download button directly to your latest GitHub Release URL:
   `https://github.com/<your-username>/<your-repo>/releases/latest/download/WorklogDesktop-win-x64.zip`

## Note on Windows SmartScreen
Unsigned `.exe` files downloaded from the internet trigger Windows SmartScreen ("More info → Run anyway") until enough users run them or you add a code-signing certificate. Distributing via open-source GitHub Releases with source code visible builds user trust immediately.

$ErrorActionPreference = "Stop"

$appDir = Join-Path $env:LOCALAPPDATA "WorklogDesktop"
$exePath = Join-Path $appDir "WorklogDesktop.exe"
$url = "https://github.com/pratik-blob/app/releases/latest/download/WorklogDesktop.exe"

Write-Host "Installing Worklog Desktop to $appDir ..." -ForegroundColor Cyan
New-Item -ItemType Directory -Force -Path $appDir | Out-Null

Get-Process -Name "WorklogDesktop" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

Invoke-WebRequest -Uri $url -OutFile $exePath -UseBasicParsing

$wsh = New-Object -ComObject WScript.Shell
$desktopLnk = Join-Path ([Environment]::GetFolderPath("Desktop")) "Worklog Desktop.lnk"
$sc1 = $wsh.CreateShortcut($desktopLnk)
$sc1.TargetPath = $exePath
$sc1.WorkingDirectory = $appDir
$sc1.Save()

$startupLnk = Join-Path ([Environment]::GetFolderPath("Startup")) "WorklogDesktop.lnk"
$sc2 = $wsh.CreateShortcut($startupLnk)
$sc2.TargetPath = $exePath
$sc2.Arguments = "--minimized"
$sc2.WorkingDirectory = $appDir
$sc2.Save()

Start-Process -FilePath $exePath -WorkingDirectory $appDir
Write-Host "Worklog Desktop installed and launched!" -ForegroundColor Green

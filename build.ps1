$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$srcDir = Join-Path $root "src"
$buildDir = Join-Path $root "build"
$distDir = Join-Path $root "dist"

$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) {
    throw "csc.exe not found at $csc"
}

New-Item -ItemType Directory -Force -Path $buildDir | Out-Null
New-Item -ItemType Directory -Force -Path $distDir | Out-Null

$outExe = Join-Path $buildDir "WorklogDesktop.exe"
$dashHtml = Join-Path $srcDir "dashboard.html"
$csFiles = Get-ChildItem $srcDir -Filter "*.cs" | ForEach-Object { $_.FullName }

& $csc /nologo /target:winexe /optimize+ /out:$outExe `
    /resource:"$dashHtml,WorklogDesktop.dashboard.html" `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    /reference:System.Web.Extensions.dll `
    $csFiles

if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

$exeSizeKb = [Math]::Round((Get-Item $outExe).Length / 1024, 1)
Write-Host "Built $outExe ($exeSizeKb KB)"

# Package portable release ZIP for free distribution
$stageDir = Join-Path $distDir "WorklogDesktop-portable"
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $stageDir | Out-Null

Copy-Item $outExe (Join-Path $stageDir "WorklogDesktop.exe")
Copy-Item (Join-Path $root "Install.bat") (Join-Path $stageDir "Install.bat")
Copy-Item (Join-Path $root "Uninstall.bat") (Join-Path $stageDir "Uninstall.bat")
Copy-Item (Join-Path $root "README.md") (Join-Path $stageDir "README.md")

$zipPath = Join-Path $distDir "WorklogDesktop-win-x64.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stageDir, $zipPath)
Remove-Item $stageDir -Recurse -Force

$zipSizeKb = [Math]::Round((Get-Item $zipPath).Length / 1024, 1)
Write-Host "Packaged $zipPath ($zipSizeKb KB)"

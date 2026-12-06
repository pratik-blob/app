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
$icoPath = Join-Path $srcDir "app.ico"
$csFiles = Get-ChildItem $srcDir -Filter "*.cs" | ForEach-Object { $_.FullName }

& $csc /nologo /target:winexe /optimize+ /win32icon:"$icoPath" /out:$outExe `
    /resource:"$dashHtml,WorklogDesktop.dashboard.html" `
    /resource:"$srcDir\anime-kaito.jpg,WorklogDesktop.anime-kaito.jpg" `
    /resource:"$srcDir\anime-hana.jpg,WorklogDesktop.anime-hana.jpg" `
    /resource:"$srcDir\anime-raijin.jpg,WorklogDesktop.anime-raijin.jpg" `
    /resource:"$srcDir\anime-homura.jpg,WorklogDesktop.anime-homura.jpg" `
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

# 1. Package portable release ZIP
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

# 2. Build Setup Installer EXE (Inno Setup if available, otherwise Windows built-in IExpress)
$setupExe = Join-Path $distDir "WorklogDesktop-Setup.exe"
if (Test-Path $setupExe) { Remove-Item $setupExe -Force }

$isccCandidates = @(
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
)
$iscc = $isccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1

if ($iscc) {
    $issPath = Join-Path $root "installer\WorklogDesktop.iss"
    & $iscc $issPath
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $setupKb = [Math]::Round((Get-Item $setupExe).Length / 1024, 1)
    Write-Host "Built Inno Setup installer: $setupExe ($setupKb KB)"
} elseif (Get-Command iexpress.exe -ErrorAction SilentlyContinue) {
    $iexStage = Join-Path $distDir "iex-stage"
    if (Test-Path $iexStage) { Remove-Item $iexStage -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $iexStage | Out-Null
    Copy-Item $outExe (Join-Path $iexStage "WorklogDesktop.exe")
    Copy-Item (Join-Path $root "Install.bat") (Join-Path $iexStage "Install.bat")

    $sedPath = Join-Path $iexStage "setup.sed"
    $sed = @"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=0
HideExtractAnimation=1
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=Install Worklog Desktop on this Windows PC?
DisplayLicense=
FinishMessage=Worklog Desktop has been installed!
TargetName=$setupExe
FriendlyName=Worklog Desktop Setup
AppLaunched=cmd /c Install.bat
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
SourceFiles=SourceFiles
[Strings]
FILE0=WorklogDesktop.exe
FILE1=Install.bat
[SourceFiles]
SourceFiles0=$iexStage
[SourceFiles0]
%FILE0%=
%FILE1%=
"@
    Set-Content -Path $sedPath -Value $sed -Encoding ASCII
    Start-Process -FilePath "iexpress.exe" -ArgumentList "/N", $sedPath -Wait -NoNewWindow
    Remove-Item $iexStage -Recurse -Force
    if (Test-Path $setupExe) {
        $setupKb = [Math]::Round((Get-Item $setupExe).Length / 1024, 1)
        Write-Host "Built IExpress installer: $setupExe ($setupKb KB)"
    }
}

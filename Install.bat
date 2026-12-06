@echo off
setlocal
set "APP_DIR=%LOCALAPPDATA%\WorklogDesktop"
set "EXE_SRC=%~dp0WorklogDesktop.exe"
if not exist "%EXE_SRC%" set "EXE_SRC=%~dp0build\WorklogDesktop.exe"

if not exist "%EXE_SRC%" (
  echo WorklogDesktop.exe not found. Run build.ps1 first.
  pause
  exit /b 1
)

echo Installing Worklog Desktop to "%APP_DIR%"...
if not exist "%APP_DIR%" mkdir "%APP_DIR%"
taskkill /IM WorklogDesktop.exe /F >nul 2>&1
copy /Y "%EXE_SRC%" "%APP_DIR%\WorklogDesktop.exe" >nul

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$s = New-Object -ComObject WScript.Shell;" ^
  "$lnk1 = $s.CreateShortcut([Environment]::GetFolderPath('Desktop') + '\Worklog Desktop.lnk');" ^
  "$lnk1.TargetPath = '%APP_DIR%\WorklogDesktop.exe'; $lnk1.WorkingDirectory = '%APP_DIR%'; $lnk1.Save();" ^
  "$lnk2 = $s.CreateShortcut([Environment]::GetFolderPath('Startup') + '\WorklogDesktop.lnk');" ^
  "$lnk2.TargetPath = '%APP_DIR%\WorklogDesktop.exe'; $lnk2.Arguments = '--minimized'; $lnk2.WorkingDirectory = '%APP_DIR%'; $lnk2.Save();"

start "" "%APP_DIR%\WorklogDesktop.exe"
echo Installed and launched Worklog Desktop!
pause

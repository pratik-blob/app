@echo off
setlocal
taskkill /IM WorklogDesktop.exe /F >nul 2>&1
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$d = [Environment]::GetFolderPath('Desktop') + '\Worklog Desktop.lnk'; if (Test-Path $d) { Remove-Item $d -Force };" ^
  "$u = [Environment]::GetFolderPath('Startup') + '\WorklogDesktop.lnk'; if (Test-Path $u) { Remove-Item $u -Force };"
if exist "%LOCALAPPDATA%\WorklogDesktop\WorklogDesktop.exe" del /F /Q "%LOCALAPPDATA%\WorklogDesktop\WorklogDesktop.exe"
echo Worklog Desktop removed (your tracked data in %%LOCALAPPDATA%%\WorklogDesktop\data was preserved).
pause

@echo off
REM Uninstaller for the K750 Solar tray applet. Stops it, removes it from
REM Program Files, deletes the Start Menu shortcut, and removes the
REM start-with-Windows entry. Elevates itself (UAC prompt).
setlocal

net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting administrator rights...
    powershell -NoProfile -Command "Start-Process -Verb RunAs -FilePath '%~f0'"
    exit /b
)

set DEST=%ProgramFiles%\K750Solar
set SM=%ProgramData%\Microsoft\Windows\Start Menu\Programs

echo Stopping K750 Solar ...
taskkill /im K750Battery.exe /f >nul 2>&1

echo Removing start-with-Windows entry ...
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v K750Solar /f >nul 2>&1
reg delete "HKCU\Software\K750Solar" /f >nul 2>&1

echo Removing Start Menu shortcut ...
if exist "%SM%\K750 Solar.lnk" del "%SM%\K750 Solar.lnk"

echo Removing "%DEST%" ...
if exist "%DEST%" rmdir /s /q "%DEST%"

echo.
echo Done. K750 Solar has been uninstalled.
pause

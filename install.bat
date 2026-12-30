@echo off
REM Installer for the K750 Solar tray applet.
REM Compiles K750Battery.cs, installs it into Program Files, adds a Start Menu
REM shortcut, and registers it to start with Windows. Needs administrator
REM rights to write to Program Files, so it elevates itself (UAC prompt).
setlocal

REM ---- self-elevate ----
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo Requesting administrator rights...
    powershell -NoProfile -Command "Start-Process -Verb RunAs -FilePath '%~f0'"
    exit /b
)
cd /d "%~dp0"

set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set DEST=%ProgramFiles%\K750Solar
set TMPEXE=%TEMP%\K750Battery.exe

if not exist "%CSC%" (
    echo Could not find the .NET compiler at "%CSC%".
    echo This machine may not have the .NET Framework 4 installed.
    pause & exit /b 1
)

echo Compiling K750Battery.cs ...
if exist "%TMPEXE%" del "%TMPEXE%"
"%CSC%" /nologo /target:winexe /win32icon:"%~dp0K750.ico" /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:"%TMPEXE%" "%~dp0K750Battery.cs"
if errorlevel 1 ( echo Build FAILED - see the errors above. & pause & exit /b 1 )
if not exist "%TMPEXE%" ( echo Build produced no exe. & pause & exit /b 1 )

echo Stopping any running copy ...
taskkill /im K750Battery.exe /f >nul 2>&1

echo Installing to "%DEST%" ...
if not exist "%DEST%" mkdir "%DEST%"
copy /y "%TMPEXE%" "%DEST%\K750Battery.exe" >nul
if errorlevel 1 ( echo Copy to Program Files FAILED. & pause & exit /b 1 )
del "%TMPEXE%" >nul 2>&1

echo Creating Start Menu shortcut ...
set SM=%ProgramData%\Microsoft\Windows\Start Menu\Programs
powershell -NoProfile -Command "$w=New-Object -ComObject WScript.Shell; $s=$w.CreateShortcut('%SM%\K750 Solar.lnk'); $s.TargetPath='%DEST%\K750Battery.exe'; $s.WorkingDirectory='%DEST%'; $s.Save()"

echo Registering start-with-Windows ...
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v K750Solar /t REG_SZ /d "\"%DEST%\K750Battery.exe\"" /f >nul

echo.
echo Done. K750 Solar is installed in "%DEST%".
echo Start it now from the Start Menu (search "K750 Solar"); it will then
echo start automatically every time you log in.
echo (Run uninstall.bat to remove it.)
pause

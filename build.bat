@echo off
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if exist K750Battery.exe del K750Battery.exe
if exist K750Battery.exe (echo Cannot delete old K750Battery.exe - it is still running. Quit it from the tray first, then rebuild. & pause & exit /b 1)
"%CSC%" /nologo /target:winexe /win32icon:K750.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /out:K750Battery.exe K750Battery.cs
if errorlevel 1 (echo Build FAILED - see the errors above.) else (echo Built K750Battery.exe)
pause

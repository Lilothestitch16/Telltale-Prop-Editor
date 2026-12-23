@echo off
rem Builds TelltalePropEditor.exe with the C# compiler that is part of Windows 10 and 11. No install needed.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" echo .NET Framework 4 compiler not found.& pause & exit /b 1
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /out:TelltalePropEditor.exe /win32icon:data\app.ico /resource:data\names.txt,names.txt /resource:data\types.txt,types.txt /resource:lib\SharpCompress.dll,SharpCompress.dll /r:lib\SharpCompress.dll,System.IO.Compression.dll,System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll src\*.cs
if errorlevel 1 (echo Build failed.) else (echo Built TelltalePropEditor.exe)
pause

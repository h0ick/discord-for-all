@echo off
setlocal
cd /d "%~dp0"
set "CSC=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
    echo The .NET Framework compiler was not found.
    exit /b 1
)
if not exist dist mkdir dist
set "FLAGS=/nologo /utf8output /codepage:65001 /warn:4 /warnaserror+ /optimize+ /platform:anycpu /r:Microsoft.CSharp.dll /r:System.Windows.Forms.dll /r:System.Runtime.Serialization.dll"
"%CSC%" %FLAGS% /target:winexe /win32icon:assets\discord-for-all.ico /out:dist\DiscordForAll.exe Launcher.cs Relay.cs Resolver.cs Setup.cs Handshake.cs
if errorlevel 1 exit /b 1
if /i not "%~1"=="test" exit /b 0
"%CSC%" %FLAGS% /target:exe /main:DiscordForAll.Tests /out:dist\Tests.exe Launcher.cs Relay.cs Resolver.cs Setup.cs Handshake.cs Tests.cs
if errorlevel 1 exit /b 1
dist\Tests.exe %2
exit /b %errorlevel%

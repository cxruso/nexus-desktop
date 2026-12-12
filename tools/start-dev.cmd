@echo off
rem Starts the dev build of the room with its dev data in devdata\ (never the real app data).
rem Pass --no-command-start to stay in desktop mode. Build first: dotnet build NexusDesktop.sln
rem The room's graphics go in devdata\data\assets (unzip NexusDesktop-assets.zip from the GitHub release there).
rem
rem It runs on the first .NET that has the 10.x Windows Desktop runtime: DOTNET_ROOT, Program Files, or the author's
rem private copy (installed from inside the Claude app, which gives its processes a private copy of %LOCALAPPDATA%:
rem seen from anywhere else it is in the app's package folder; started from inside the app, the room is ended
rem together with the app's command shell, so start it from outside, see D55).
setlocal
for %%D in ("%DOTNET_ROOT%" "%ProgramFiles%\dotnet" "%LOCALAPPDATA%\Microsoft\dotnet10" "%LOCALAPPDATA%\Packages\Claude_pzs8sxrjxfjjc\LocalCache\Local\Microsoft\dotnet10") do (
  if not "%%~D"=="" dir /b /ad "%%~D\shared\Microsoft.WindowsDesktop.App\10.*" >nul 2>&1 && (set "FOUND=%%~D" & goto :found)
)
echo .NET 10 not found: install the .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0
exit /b 1
:found
set "DOTNET_ROOT=%FOUND%"
set "APP=%~dp0.."
start "" "%APP%\src\NexusDesktop.Host\bin\Debug\NexusDesktop.exe" --dev --data "%APP%\devdata" %*

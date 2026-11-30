@echo off
rem Builds the game and starts it. Double-click, or run from a terminal.
rem Set DOTNET_ROOT and GODOT first if your .NET 8 SDK and Godot .NET build live elsewhere.
setlocal
if not defined DOTNET_ROOT set "DOTNET_ROOT=D:\Coding Tools\dotnet8"
if not defined GODOT set "GODOT=D:\Coding Tools\Godot_dotnet\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64.exe"
set "PATH=%DOTNET_ROOT%;%PATH%"
set DOTNET_CLI_TELEMETRY_OPTOUT=1

if not exist "%DOTNET_ROOT%\dotnet.exe" (
  echo The .NET 8 SDK was not found at "%DOTNET_ROOT%". Set DOTNET_ROOT to its folder.
  pause & exit /b 1
)
if not exist "%GODOT%" (
  echo Godot was not found at "%GODOT%". Set GODOT to the Godot .NET executable.
  pause & exit /b 1
)

echo Building...
dotnet build "%~dp0game\CrowsGame.csproj" --nologo -v q
if errorlevel 1 (
  echo The game did not build.
  pause & exit /b 1
)
start "" "%GODOT%" --path "%~dp0game"

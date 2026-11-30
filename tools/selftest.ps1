# Builds the game, lets it play two rounds on its own, and saves a screenshot of each screen.
# Usage: tools\selftest.ps1 [-Shots <folder>] [-Seed <number>]
# Paths to the .NET SDK and Godot come from play.cmd's defaults unless DOTNET_ROOT / GODOT are set.
param(
    [string]$Shots = (Join-Path $env:TEMP "crows-shots"),
    [string]$Seed = "5"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
if (-not $env:DOTNET_ROOT) { $env:DOTNET_ROOT = "D:\Coding Tools\dotnet8" }
if (-not $env:GODOT) { $env:GODOT = "D:\Coding Tools\Godot_dotnet\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe" }
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"

& dotnet build (Join-Path $repo "game\CrowsGame.csproj") --nologo -v q | Select-String -Pattern "error|Error\(s\)" | ForEach-Object { $_.Line }
if ($LASTEXITCODE -ne 0) { throw "The game did not build." }

if (Test-Path $Shots) { Remove-Item $Shots -Recurse -Force }
$env:CROWS_SHOTS = $Shots
$env:CROWS_SEED = $Seed
& $env:GODOT --path (Join-Path $repo "game") 2>&1 | ForEach-Object { "$_" } | Select-Object -Last 12
Get-ChildItem $Shots | Select-Object Name, Length

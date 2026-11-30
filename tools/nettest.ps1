# Plays a networked match with nobody at the controls: one host and one or more guests on this
# machine, each a real copy of the game with a bot pressing the buttons, plus bots in the
# spare seats. Every copy prints its final state hash; they must all be the same.
# Usage: tools\nettest.ps1 [-Guests 1] [-Bots 1] [-Rounds 2] [-Shots <folder>] [-Port 27015]
param(
    [int]$Guests = 1,
    [int]$Bots = 1,
    [int]$Rounds = 2,
    [string]$Shots = "",
    [int]$Port = 27015,
    [string]$Seed = "7"
)

$ErrorActionPreference = "Stop"
$repo = Split-Path $PSScriptRoot -Parent
if (-not $env:DOTNET_ROOT) { $env:DOTNET_ROOT = "D:\Coding Tools\dotnet8" }
if (-not $env:GODOT) { $env:GODOT = "D:\Coding Tools\Godot_dotnet\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe" }
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = "1"

& dotnet build (Join-Path $repo "game\CrowsGame.csproj") --nologo -v q | Select-String -Pattern "error|Error\(s\)" | ForEach-Object { $_.Line }
if ($LASTEXITCODE -ne 0) { throw "The game did not build." }

$logs = Join-Path $env:TEMP "crows-nettest"
if (Test-Path $logs) { Remove-Item $logs -Recurse -Force }
New-Item -ItemType Directory $logs | Out-Null
$game = Join-Path $repo "game"
$env:CROWS_SEED = $Seed
$env:CROWS_ROUNDS = "$Rounds"

function Start-Copy([string]$name, [string]$auto) {
    $env:CROWS_AUTO = $auto
    $env:CROWS_SHOTS = if ($Shots) { Join-Path $Shots $name } else { "" }
    Start-Process -FilePath $env:GODOT -ArgumentList "--path", "`"$game`"", "--resolution", "1600x900" `
        -RedirectStandardOutput (Join-Path $logs "$name.log") -RedirectStandardError (Join-Path $logs "$name.err") -PassThru -WindowStyle Minimized
}

$copies = @(Start-Copy "host" "host:${Port}:${Guests}:${Bots}")
Start-Sleep -Seconds 4
for ($i = 1; $i -le $Guests; $i++) { $copies += Start-Copy "guest$i" "join:127.0.0.1:$Port" }

$copies | Wait-Process -Timeout 1500 -ErrorAction SilentlyContinue
$copies | Where-Object { -not $_.HasExited } | ForEach-Object { $_.Kill(); "A copy had to be stopped." }

$lines = Get-ChildItem $logs -Filter *.log | ForEach-Object { $n = $_.BaseName; Get-Content $_.FullName | Select-String "auto:|ERROR|Exception" | ForEach-Object { "${n}: $($_.Line)" } }
$lines
$hashes = $lines | Select-String "final hash (\w+)" | ForEach-Object { $_.Matches[0].Groups[1].Value } | Sort-Object -Unique
if ($hashes.Count -eq 1 -and ($lines | Select-String "final hash").Count -eq $Guests + 1) { "IN STEP: every copy ended on $hashes" } else { "OUT OF STEP or incomplete" }

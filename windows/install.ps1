<#
.SYNOPSIS
  Installs (or updates, or removes) Tube for the current user, from dist-windows\Tube.

.DESCRIPTION
  Copies the app built by publish.ps1 to %LOCALAPPDATA%\Programs\Tube and adds a Start menu
  shortcut. An existing tube.json is kept. No admin rights needed.

  Coming from an old name (Station, or Tunebox before that): the old install is stopped, its settings and
  data folder are migrated, and the old install and its shortcuts are removed. Deprecated, to be dropped later.

.EXAMPLE
  pwsh windows/publish.ps1; pwsh windows/install.ps1
  pwsh windows/install.ps1 -DesktopShortcut
  pwsh windows/install.ps1 -Uninstall

  PIN gate: the app skips the PIN with the server's device key ("deviceKey" in tube.json, sent as X-Transit-Device to
  the server only). Pass -DeviceKey <key>, or leave it out: the key is then read from the environment variable
  TRANSIT_DEVICE_KEY, or from the file given with -EnvFile (a .env that holds TRANSIT_DEVICE_KEY), and written
  only when tube.json has none. The key is never printed.
#>
param(
  [switch]$DesktopShortcut,
  [switch]$Uninstall,
  # PIN gate device key (the servers' TRANSIT_DEVICE_KEY). Order: -DeviceKey, $env:TRANSIT_DEVICE_KEY, -EnvFile; the last two only when tube.json has none.
  [string]$DeviceKey,
  # A .env file that holds TRANSIT_DEVICE_KEY (for example the one next to your server's compose file).
  [string]$EnvFile,
  # Testing only: put the Start menu / desktop shortcuts under this folder instead of the real ones.
  [string]$ShortcutRoot
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$src = Join-Path $root 'dist-windows\Tube'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\Tube'
$programsDir = if ($ShortcutRoot) { Join-Path $ShortcutRoot 'Programs' } else { [Environment]::GetFolderPath('Programs') }
$desktopDir = if ($ShortcutRoot) { Join-Path $ShortcutRoot 'Desktop' } else { [Environment]::GetFolderPath('Desktop') }
New-Item -ItemType Directory -Force $programsDir, $desktopDir | Out-Null
$startLnk = Join-Path $programsDir 'Tube.lnk'
$deskLnk = Join-Path $desktopDir 'Tube.lnk'

function Stop-Tube([string]$dir = $dest, [string[]]$names = @('Tube', 'tube-server')) {
  # tube-server: a bundled server left running by an old install.
  # Only processes that run from the install folder (not a dev build elsewhere).
  Get-Process $names -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(3000)) { $_.Kill($true) } }
}

if ($Uninstall) {
  Stop-Tube
  Remove-Item $startLnk, $deskLnk -ErrorAction SilentlyContinue
  Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
  Write-Host "Removed $dest and the shortcuts. Settings and cache in $env:LOCALAPPDATA\Tube were kept; delete that folder to remove them too."
  return
}

function Move-FromOldName([string]$name, [string]$serverName) {
  # Carry over an old install's settings (<name>.json) and data folder, then remove the old install and its shortcuts.
  $oldDest = Join-Path $env:LOCALAPPDATA "Programs\$name"
  $oldData = Join-Path $env:LOCALAPPDATA $name
  $newData = Join-Path $env:LOCALAPPDATA 'Tube'
  if (Test-Path $oldDest) {
    Stop-Tube $oldDest @($name, $serverName)
    $oldJson = Join-Path $oldDest "$($name.ToLowerInvariant()).json"
    $newJson = Join-Path $dest 'tube.json'
    if ((Test-Path $oldJson) -and -not (Test-Path $newJson)) {
      New-Item -ItemType Directory -Force $dest | Out-Null
      Copy-Item $oldJson $newJson
    }
    Remove-Item -Recurse -Force $oldDest -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $programsDir "$name.lnk"), (Join-Path $desktopDir "$name.lnk") -ErrorAction SilentlyContinue
    Write-Host "Migrated the old $name install ($oldDest) to $dest."
  }
  if ((Test-Path $oldData) -and -not (Test-Path $newData)) {
    # The old app must not hold its WebView2 profile open (it may run from elsewhere, e.g. a zip).
    Get-Process $name -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(3000)) { $_.Kill($true) } }
    Move-Item $oldData $newData
    Write-Host "Moved $oldData to $newData."
  }
}

# Deprecated: the app was called Station until 0.1.0, and Tunebox before that.
function Move-FromStation { Move-FromOldName 'Station' 'station-server' }
function Move-FromTunebox { Move-FromOldName 'Tunebox' 'tunebox-server' }

if (-not (Test-Path (Join-Path $src 'Tube.exe'))) { throw "No bundle in $src. Run windows/publish.ps1 first." }

Move-FromStation
Move-FromTunebox
Stop-Tube
New-Item -ItemType Directory -Force $dest | Out-Null
$keep = Join-Path $dest 'tube.json'
$saved = if (Test-Path $keep) { Get-Content -Raw $keep } else { $null }
# Old bundles carried a server, the web client and yt-dlp: the server runs only in Docker now, so remove them.
Remove-Item -Recurse -Force (Join-Path $dest 'server'), (Join-Path $dest 'web') -ErrorAction SilentlyContinue
Remove-Item -Force (Join-Path $dest 'yt-dlp.exe'), (Join-Path $dest 'deno.exe') -ErrorAction SilentlyContinue
Copy-Item -Recurse -Force (Join-Path $src '*') $dest
if ($saved) { Set-Content -NoNewline -Path $keep -Value $saved }

# PIN gate device key: a text edit, so the other keys and the comments of tube.json stay as they are.
function Set-DeviceKey([string]$path, [string]$key) {
  $text = if (Test-Path $path) { Get-Content -Raw $path } else { "{`n}`n" }
  $esc = $key.Replace('\', '\').Replace('"', '\"')
  $line = '"deviceKey": "' + $esc + '"'
  $existing = '"deviceKey"\s*:\s*"(?:[^"\\]|\\.)*"'
  if ($text -match $existing) { $text = [regex]::Replace($text, $existing, [System.Text.RegularExpressions.MatchEvaluator]{ param($m) $line }) }
  elseif ($text -match '(?m)^\s*\{') { $text = ([regex]'(?m)^([ \t]*\{)').Replace($text, [System.Text.RegularExpressions.MatchEvaluator]{ param($m) $m.Groups[1].Value + "`n  " + $line + "," }, 1) }
  else { $text = "{`n  " + $line + "`n}`n" }
  Set-Content -NoNewline -Path $path -Value $text
}
$hasKey = (Test-Path $keep) -and ((Get-Content -Raw $keep) -match '"deviceKey"\s*:\s*"[^"]+"')
$newKey = $DeviceKey
if (-not $newKey -and -not $hasKey) {
  $newKey = $env:TRANSIT_DEVICE_KEY
  if (-not $newKey -and $EnvFile) {
    if (-not (Test-Path -LiteralPath $EnvFile)) { throw "EnvFile not found: $EnvFile" }
    $line = Get-Content -LiteralPath $EnvFile | Where-Object { $_ -match '^\s*TRANSIT_DEVICE_KEY\s*=' } | Select-Object -Last 1
    if ($line) { $newKey = ($line -replace '^\s*TRANSIT_DEVICE_KEY\s*=\s*', '').Trim().Trim('"').Trim("'") }
  }
}
if ($newKey) { Set-DeviceKey $keep $newKey; Write-Host 'Device key written to tube.json (PIN gate: this app skips the PIN).' }
elseif (-not $hasKey) { Write-Host 'No device key (PIN gate): pass -DeviceKey, set $env:TRANSIT_DEVICE_KEY or pass -EnvFile <path>. Without it the app shows the PIN screen if the server has a gate.' }

$shell = New-Object -ComObject WScript.Shell
foreach ($lnk in @($startLnk) + $(if ($DesktopShortcut) { @($deskLnk) } else { @() })) {
  $s = $shell.CreateShortcut($lnk)
  $s.TargetPath = Join-Path $dest 'Tube.exe'
  $s.WorkingDirectory = $dest
  $s.Description = 'Tube - YouTube Music player'
  $s.Save()
}

Write-Host "Installed to $dest (Start menu: Tube). The app needs the Tube server container (default http://localhost:7336)." -ForegroundColor Green

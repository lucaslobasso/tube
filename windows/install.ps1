<#
.SYNOPSIS
  Installs (or updates, or removes) Station for the current user, from dist-windows\Station.

.DESCRIPTION
  Copies the bundle built by publish.ps1 to %LOCALAPPDATA%\Programs\Station and adds a Start menu
  shortcut. An existing station.json is kept. No admin rights needed.

  Coming from the old name (Tunebox): the old install, its shortcuts and its data folder are migrated and removed.

.EXAMPLE
  pwsh windows/publish.ps1; pwsh windows/install.ps1
  pwsh windows/install.ps1 -DesktopShortcut
  pwsh windows/install.ps1 -Uninstall
#>
param(
  [switch]$DesktopShortcut,
  [switch]$Uninstall,
  # Testing only: put the Start menu / desktop shortcuts under this folder instead of the real ones.
  [string]$ShortcutRoot
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$src = Join-Path $root 'dist-windows\Station'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\Station'
$programsDir = if ($ShortcutRoot) { Join-Path $ShortcutRoot 'Programs' } else { [Environment]::GetFolderPath('Programs') }
$desktopDir = if ($ShortcutRoot) { Join-Path $ShortcutRoot 'Desktop' } else { [Environment]::GetFolderPath('Desktop') }
New-Item -ItemType Directory -Force $programsDir, $desktopDir | Out-Null
$startLnk = Join-Path $programsDir 'Station.lnk'
$deskLnk = Join-Path $desktopDir 'Station.lnk'

function Stop-Station([string]$dir = $dest, [string[]]$names = @('Station', 'station-server')) {
  # Only processes that run from the install folder (not a dev build elsewhere).
  Get-Process $names -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($dir, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(3000)) { $_.Kill($true) } }
}

if ($Uninstall) {
  Stop-Station
  Remove-Item $startLnk, $deskLnk -ErrorAction SilentlyContinue
  Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
  Write-Host "Removed $dest and the shortcuts. Settings and cache in $env:LOCALAPPDATA\Station were kept; delete that folder to remove them too."
  return
}

function Move-FromTunebox {
  # The app used to be called Tunebox. Carry over its settings, then remove the old install, shortcuts and data folder.
  $oldDest = Join-Path $env:LOCALAPPDATA 'Programs\Tunebox'
  $oldData = Join-Path $env:LOCALAPPDATA 'Tunebox'
  $newData = Join-Path $env:LOCALAPPDATA 'Station'
  if (Test-Path $oldDest) {
    Stop-Station $oldDest @('Tunebox', 'tunebox-server')
    $oldJson = Join-Path $oldDest 'tunebox.json'
    $newJson = Join-Path $dest 'station.json'
    if ((Test-Path $oldJson) -and -not (Test-Path $newJson)) {
      New-Item -ItemType Directory -Force $dest | Out-Null
      Copy-Item $oldJson $newJson
    }
    Remove-Item -Recurse -Force $oldDest -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $programsDir 'Tunebox.lnk'), (Join-Path $desktopDir 'Tunebox.lnk') -ErrorAction SilentlyContinue
    Write-Host "Migrated the old Tunebox install ($oldDest) to $dest."
  }
  if ((Test-Path $oldData) -and -not (Test-Path $newData)) {
    Move-Item $oldData $newData
    Write-Host "Moved $oldData to $newData."
  }
}

if (-not (Test-Path (Join-Path $src 'Station.exe'))) { throw "No bundle in $src. Run windows/publish.ps1 first." }

Move-FromTunebox
Stop-Station
New-Item -ItemType Directory -Force $dest | Out-Null
$keep = Join-Path $dest 'station.json'
$saved = if (Test-Path $keep) { Get-Content -Raw $keep } else { $null }
# Replace program files; leave yt-dlp.exe and settings the user may have put there.
Remove-Item -Recurse -Force (Join-Path $dest 'server'), (Join-Path $dest 'web') -ErrorAction SilentlyContinue
Copy-Item -Recurse -Force (Join-Path $src '*') $dest
if ($saved) { Set-Content -NoNewline -Path $keep -Value $saved }

$shell = New-Object -ComObject WScript.Shell
foreach ($lnk in @($startLnk) + $(if ($DesktopShortcut) { @($deskLnk) } else { @() })) {
  $s = $shell.CreateShortcut($lnk)
  $s.TargetPath = Join-Path $dest 'Station.exe'
  $s.WorkingDirectory = $dest
  $s.Description = 'Station - YouTube Music player'
  $s.Save()
}

# Read PATH fresh: this shell may predate a `winget install yt-dlp`.
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$ytdlp = (Get-Command yt-dlp -ErrorAction SilentlyContinue) -or (Test-Path (Join-Path $dest 'yt-dlp.exe'))
Write-Host "Installed to $dest (Start menu: Station)." -ForegroundColor Green
if (-not $ytdlp) { Write-Host 'yt-dlp was not found: songs will not play until you run  winget install yt-dlp.yt-dlp' -ForegroundColor Yellow }

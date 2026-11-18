<#
.SYNOPSIS
  Installs (or updates, or removes) Tunebox for the current user, from dist-windows\Tunebox.

.DESCRIPTION
  Copies the bundle built by publish.ps1 to %LOCALAPPDATA%\Programs\Tunebox and adds a Start menu
  shortcut. An existing tunebox.json is kept. No admin rights needed.

.EXAMPLE
  pwsh windows/publish.ps1; pwsh windows/install.ps1
  pwsh windows/install.ps1 -DesktopShortcut
  pwsh windows/install.ps1 -Uninstall
#>
param(
  [switch]$DesktopShortcut,
  [switch]$Uninstall
)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$src = Join-Path $root 'dist-windows\Tunebox'
$dest = Join-Path $env:LOCALAPPDATA 'Programs\Tunebox'
$startLnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'Tunebox.lnk'
$deskLnk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'Tunebox.lnk'

function Stop-Tunebox {
  # Only processes that run from the install folder (not a dev build elsewhere).
  Get-Process Tunebox, tunebox-server -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($dest, [StringComparison]::OrdinalIgnoreCase) } |
    ForEach-Object { $_.CloseMainWindow() | Out-Null; if (-not $_.WaitForExit(3000)) { $_.Kill($true) } }
}

if ($Uninstall) {
  Stop-Tunebox
  Remove-Item $startLnk, $deskLnk -ErrorAction SilentlyContinue
  Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
  Write-Host "Removed $dest and the shortcuts. Settings and cache in $env:LOCALAPPDATA\Tunebox were kept; delete that folder to remove them too."
  return
}

if (-not (Test-Path (Join-Path $src 'Tunebox.exe'))) { throw "No bundle in $src. Run windows/publish.ps1 first." }

Stop-Tunebox
New-Item -ItemType Directory -Force $dest | Out-Null
$keep = Join-Path $dest 'tunebox.json'
$saved = if (Test-Path $keep) { Get-Content -Raw $keep } else { $null }
# Replace program files; leave yt-dlp.exe and settings the user may have put there.
Remove-Item -Recurse -Force (Join-Path $dest 'server'), (Join-Path $dest 'web') -ErrorAction SilentlyContinue
Copy-Item -Recurse -Force (Join-Path $src '*') $dest
if ($saved) { Set-Content -NoNewline -Path $keep -Value $saved }

$shell = New-Object -ComObject WScript.Shell
foreach ($lnk in @($startLnk) + $(if ($DesktopShortcut) { @($deskLnk) } else { @() })) {
  $s = $shell.CreateShortcut($lnk)
  $s.TargetPath = Join-Path $dest 'Tunebox.exe'
  $s.WorkingDirectory = $dest
  $s.Description = 'Tunebox - YouTube Music player'
  $s.Save()
}

# Read PATH fresh: this shell may predate a `winget install yt-dlp`.
$env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
$ytdlp = (Get-Command yt-dlp -ErrorAction SilentlyContinue) -or (Test-Path (Join-Path $dest 'yt-dlp.exe'))
Write-Host "Installed to $dest (Start menu: Tunebox)." -ForegroundColor Green
if (-not $ytdlp) { Write-Host 'yt-dlp was not found: songs will not play until you run  winget install yt-dlp.yt-dlp' -ForegroundColor Yellow }

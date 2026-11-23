<#
.SYNOPSIS
  Builds the Windows bundle: dist-windows\Tube\ and dist-windows\Tube-<version>-win-x64.zip.

.DESCRIPTION
  Layout of the bundle:
    Tube.exe            the app (needs the .NET 11 Desktop Runtime and WebView2, both standard on Windows 11)
    tube.json           settings (created with defaults if missing)
    server\tube-server.exe  the Tube server (Native AOT, no runtime needed)
    web\                   the web client the server serves
  yt-dlp is not bundled: install it (winget install yt-dlp.yt-dlp) or drop yt-dlp.exe next to Tube.exe.

.EXAMPLE
  pwsh windows/publish.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$out = Join-Path $root 'dist-windows\Tube'
# One version source: client/package.json (the web client, Tizen config.xml and this bundle).
$version = (Get-Content -Raw (Join-Path $root 'client\package.json') | ConvertFrom-Json).version

function Step($what) { Write-Host "`n== $what" -ForegroundColor Cyan }
function Check($what) { if ($LASTEXITCODE -ne 0) { throw "$what failed (exit $LASTEXITCODE)" } }

Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $out | Out-Null

Step 'Web client'
Push-Location (Join-Path $root 'client')
try {
  if (-not (Test-Path node_modules)) { npm ci --no-fund --no-audit; Check 'npm ci' }
  npm run build; Check 'client build'
} finally { Pop-Location }
Copy-Item -Recurse (Join-Path $root 'client\dist') (Join-Path $out 'web')

Step 'Server (Native AOT)'
dotnet publish (Join-Path $root 'server\Tube.Server') -c Release -r win-x64 -o (Join-Path $out 'server') --nologo
Check 'server publish'
Get-ChildItem (Join-Path $out 'server') -Include *.pdb, *.staticwebassets.*.json -Recurse | Remove-Item

Step 'Windows app'
dotnet publish (Join-Path $root 'windows\Tube.Windows') -c Release -o $out --nologo -p:Version=$version
Check 'app publish'
Get-ChildItem $out -File | Where-Object { $_.Extension -in '.pdb', '.xml' } | Remove-Item

$json = Join-Path $out 'tube.json'
if (-not (Test-Path $json)) {
  @'
{
  // Empty: Tube starts its own server. Or point it at one elsewhere, e.g. "http://192.168.1.20:7336".
  "server": "",
  "port": 7336,
  // Empty: yt-dlp.exe next to Tube.exe, else yt-dlp on PATH.
  "ytDlp": "",
  // true: closing the window keeps the music playing in the tray.
  "closeToTray": false,
  // Path to a YouTube Music cookies.txt for the bundled server (signs in; see the README). Empty: no account.
  "cookies": "",
  // true: low consumption (lower audio quality, smaller art, no preloading, less memory while hidden).
  "lowConsumption": false
}
'@ | Set-Content -Encoding utf8 $json
}

Step 'Zip'
$zip = Join-Path $root "dist-windows\Tube-$version-win-x64.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
$size = (Get-ChildItem -Recurse $out | Measure-Object Length -Sum).Sum / 1MB
Write-Host ("`nBundle: {0} ({1:N1} MB)`nZip:    {2}" -f $out, $size, $zip) -ForegroundColor Green

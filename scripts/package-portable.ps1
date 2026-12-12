$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$pkg = Get-Content -Raw -Path (Join-Path $root 'package.json') | ConvertFrom-Json
$version = $pkg.version

$electronDist = Join-Path $root 'node_modules\electron\dist'
if (!(Test-Path (Join-Path $electronDist 'electron.exe'))) {
  throw "Electron binary not found at $electronDist"
}

$releaseRoot = Join-Path $root 'release'
$outDir = Join-Path $releaseRoot 'GlassCopy-win-x64'
$appDir = Join-Path $outDir 'resources\app'
$archive7z = Join-Path $releaseRoot "GlassCopy-v$version-win-x64.7z"
$archiveZip = Join-Path $releaseRoot "GlassCopy-v$version-win-x64.zip"

if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
if (Test-Path $archive7z) { Remove-Item -Force $archive7z }
if (Test-Path $archiveZip) { Remove-Item -Force $archiveZip }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# Copy Electron prebuilt runtime and strip unused Chromium locales/licenses (~52 MB saved)
Copy-Item -Path (Join-Path $electronDist '*') -Destination $outDir -Recurse -Force
Get-ChildItem (Join-Path $outDir 'locales') -Filter '*.pak' -ErrorAction SilentlyContinue |
  Where-Object { $_.Name -notin @('en-US.pak', 'zh-CN.pak') } |
  Remove-Item -Force
Remove-Item (Join-Path $outDir 'LICENSES.chromium.html') -Force -ErrorAction SilentlyContinue

# Rename electron.exe -> GlassCopy.exe and remove default_app.asar
Move-Item -Path (Join-Path $outDir 'electron.exe') -Destination (Join-Path $outDir 'GlassCopy.exe') -Force
$defaultAsar = Join-Path $outDir 'resources\default_app.asar'
if (Test-Path $defaultAsar) { Remove-Item -Force $defaultAsar }

# Copy application bundle into resources/app
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
Copy-Item -Path (Join-Path $root 'package.json') -Destination $appDir -Force
Copy-Item -Path (Join-Path $root 'electron') -Destination (Join-Path $appDir 'electron') -Recurse -Force
Copy-Item -Path (Join-Path $root 'dist') -Destination (Join-Path $appDir 'dist') -Recurse -Force
New-Item -ItemType Directory -Force -Path (Join-Path $appDir 'native') | Out-Null
Copy-Item -Path (Join-Path $root 'native\CopySensor.exe') -Destination (Join-Path $appDir 'native\CopySensor.exe') -Force

# Prefer 7-Zip LZMA2 (~65 MB) when available, otherwise fall back to zip
$sevenZip = 'C:\Program Files\7-Zip\7z.exe'
if (Test-Path $sevenZip) {
  & $sevenZip a -t7z -m0=lzma2 -mx=9 -md=64m -mfb=64 -ms=on $archive7z (Join-Path $outDir '*') | Out-Null
  Write-Output "Packaged portable release: $archive7z"
} else {
  Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $archiveZip -CompressionLevel Optimal
  Write-Output "Packaged portable release: $archiveZip"
}

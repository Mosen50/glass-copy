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
$zipPath = Join-Path $releaseRoot "GlassCopy-v$version-win-x64.zip"

if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# Copy Electron prebuilt runtime
Copy-Item -Path (Join-Path $electronDist '*') -Destination $outDir -Recurse -Force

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

# Zip portable release
Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
Write-Output "Packaged portable release: $zipPath"

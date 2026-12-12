$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$pkg = Get-Content -Raw -Path (Join-Path $root 'package.json') | ConvertFrom-Json
$version = $pkg.version

$binDir = Join-Path $root 'native\bin'
if (!(Test-Path (Join-Path $binDir 'GlassCopy.exe'))) {
  throw "Native WebView2 host not found at $binDir\GlassCopy.exe. Run npm run build first."
}

$releaseRoot = Join-Path $root 'release'
$outDir = Join-Path $releaseRoot 'GlassCopy-win-x64'
$zipPath = Join-Path $releaseRoot "GlassCopy-v$version-win-x64.zip"

if (Test-Path $outDir) { Remove-Item -Recurse -Force $outDir }
if (Test-Path $zipPath) { Remove-Item -Force $zipPath }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# Copy native WebView2 host, WebView2 loader DLLs, CopySensor.exe, and built React UI
Copy-Item -Path (Join-Path $binDir 'GlassCopy.exe') -Destination $outDir -Force
Copy-Item -Path (Join-Path $binDir 'Microsoft.Web.WebView2.Core.dll') -Destination $outDir -Force
Copy-Item -Path (Join-Path $binDir 'Microsoft.Web.WebView2.Wpf.dll') -Destination $outDir -Force
Copy-Item -Path (Join-Path $binDir 'WebView2Loader.dll') -Destination $outDir -Force
Copy-Item -Path (Join-Path $root 'native\CopySensor.exe') -Destination $outDir -Force
Copy-Item -Path (Join-Path $root 'dist') -Destination (Join-Path $outDir 'dist') -Recurse -Force

Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
$sizeKB = [math]::Round((Get-Item $zipPath).Length / 1KB, 1)
Write-Output "Packaged ultra-lightweight WebView2 release: $zipPath ($sizeKB KB)"

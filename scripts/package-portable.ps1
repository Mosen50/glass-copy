$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$binDir = Join-Path $root 'native\bin'
$hostExe = Join-Path $binDir 'GlassCopy.exe'
if (!(Test-Path -LiteralPath $hostExe -PathType Leaf)) {
  throw "Native WebView2 host not found at $hostExe. Run npm run build first."
}
$version = (Get-Item -LiteralPath $hostExe).VersionInfo.ProductVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw "Invalid native release version '$version' in $hostExe." }

$releaseRoot = Join-Path $root 'release'
$outDir = Join-Path $releaseRoot 'GlassCopy-win-x64'
$zipPath = Join-Path $releaseRoot "GlassCopy-v$version-win-x64.zip"

if (Test-Path -LiteralPath $releaseRoot) {
  $release = Get-Item -LiteralPath $releaseRoot -Force
  if ($release.Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw "Expected a regular release directory at $releaseRoot."
  }
}
if (Test-Path -LiteralPath $outDir) {
  $staging = Get-Item -LiteralPath $outDir -Force
  if ($staging.FullName -ne [IO.Path]::GetFullPath($outDir) -or
      ($staging.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw "Expected a regular staging directory at $outDir."
  }
  Remove-Item -LiteralPath $staging.FullName -Recurse -Force
}
if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath -Force }
New-Item -ItemType Directory -Force -Path $outDir | Out-Null

# Copy native WebView2 host, WebView2 loader DLLs, CopySensor.exe, and built React UI
Copy-Item -LiteralPath $hostExe -Destination $outDir -Force
Copy-Item -Path (Join-Path $binDir 'Microsoft.Web.WebView2.Core.dll') -Destination $outDir -Force
Copy-Item -Path (Join-Path $binDir 'Microsoft.Web.WebView2.Wpf.dll') -Destination $outDir -Force
Copy-Item -Path (Join-Path $binDir 'WebView2Loader.dll') -Destination $outDir -Force
Copy-Item -Path (Join-Path $root 'native\CopySensor.exe') -Destination $outDir -Force
Copy-Item -Path (Join-Path $root 'dist') -Destination (Join-Path $outDir 'dist') -Recurse -Force

Compress-Archive -Path (Join-Path $outDir '*') -DestinationPath $zipPath -CompressionLevel Optimal
$sizeKB = [math]::Round((Get-Item $zipPath).Length / 1KB, 1)
Write-Output "Packaged ultra-lightweight WebView2 release: $zipPath ($sizeKB KB)"

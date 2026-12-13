$ErrorActionPreference = 'Stop'

$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\WPF'
$wv2Lib = Join-Path $PSScriptRoot 'webview2\lib\net462'
$wv2Native = Join-Path $PSScriptRoot 'webview2\runtimes\win-x64\native\WebView2Loader.dll'

if (!(Test-Path $csc)) { throw "C# compiler not found at $csc" }
if (!(Test-Path (Join-Path $wv2Lib 'Microsoft.Web.WebView2.Wpf.dll'))) {
  throw "WebView2 SDK not found in $wv2Lib. Download Microsoft.Web.WebView2 first."
}

$outDir = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outExe = Join-Path $outDir 'GlassCopy.exe'
$source = Join-Path $PSScriptRoot 'GlassCopyHost.cs'
$iconPath = Join-Path $PSScriptRoot 'GlassCopy.ico'
if (!(Test-Path -LiteralPath $iconPath -PathType Leaf)) {
  & (Join-Path (Split-Path -Parent $PSScriptRoot) 'scripts\make-icon.ps1')
}

& $csc `
  /nologo `
  /langversion:5 `
  /target:winexe `
  /platform:x64 `
  /optimize+ `
  /warn:4 `
  /warnaserror+ `
  "/out:$outExe" `
  "/win32icon:$iconPath" `
  "/r:$wpf\PresentationFramework.dll" `
  "/r:$wpf\PresentationCore.dll" `
  "/r:$wpf\WindowsBase.dll" `
  /r:System.Xaml.dll `
  /r:System.Windows.Forms.dll `
  /r:System.Drawing.dll `
  /r:System.Web.Extensions.dll `
  "/r:$wv2Lib\Microsoft.Web.WebView2.Core.dll" `
  "/r:$wv2Lib\Microsoft.Web.WebView2.Wpf.dll" `
  $source

if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item (Join-Path $wv2Lib 'Microsoft.Web.WebView2.Core.dll') $outDir -Force
Copy-Item (Join-Path $wv2Lib 'Microsoft.Web.WebView2.Wpf.dll') $outDir -Force
Copy-Item $wv2Native $outDir -Force

Write-Output "Built $outExe"

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Get-CSharpCode {
    param([string]$Path)

    # Ignore braces and call-like text inside comments, strings and character literals.
    $tokens = @'
//[^\r\n]*|/\*[\s\S]*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*'
'@
    $source = Get-Content -Raw -LiteralPath $Path
    [regex]::Replace($source, $tokens, {
        param($token)
        if ($token.Value -ceq '"dismiss"') { return $token.Value }
        return ' '
    })
}

function Get-CSharpBlock {
    param([string]$Source, [string]$Header)

    $block = [regex]::Match($Source, $Header + '\s*(?<body>\{(?:(?>[^{}]+)|(?<nested>\{)|(?<-nested>\}))*(?(nested)(?!))\})')
    if (!$block.Success) { throw "Could not find the C# block matching $Header." }
    $block.Groups['body'].Value
}

function Test-NativeInputSafety {
    $sensor = Get-CSharpCode (Join-Path $root 'native\CopySensor.cs')
    foreach ($method in 'OnMouse', 'OnKeyboard', 'EmitDismiss') {
        $body = Get-CSharpBlock $sensor "\b(?:IntPtr|void)\s+$method\s*\([^)]*\)"
        if ($body -match '\b(?:Console\s*\.\s*WriteLine|GetForegroundWindow|GetCaret|GetSystemMetrics|GetDoubleClickTime|GetAsyncKeyState|FinishMouseGesture|lock)\s*\(') {
            throw "CopySensor.$method performs work on the input hook thread."
        }
    }

    $hostCode = Get-CSharpCode (Join-Path $root 'native\GlassCopyHost.cs')
    $dismiss = Get-CSharpBlock $hostCode '\bif\s*\(\s*type\s*==\s*"dismiss"\s*\)'
    if ($dismiss -match '\bShowOverlayTemporarily\s*\(' -or $dismiss -notmatch '\bHideOverlayImmediately\s*\(') {
        throw 'The native dismiss handler must hide the overlay immediately.'
    }

    $window = Get-CSharpBlock $hostCode '\bclass\s+OverlayHostWindow\b[^{}]*'
    if ($hostCode -match '\bEnableWindow\s*\(\s*overlayHwndHost\s*\.\s*Handle\b' -or
        $window -match '\bEnableWindow\s*\(\s*Handle\b') {
        throw 'GlassCopy must never call EnableWindow on the overlay HWND.'
    }
    if ($hostCode -match '\bEnableWindow\s*\(') {
        $methods = [regex]::Matches($hostCode, '(?m)^\s*(?:public|private|protected|internal)\s+[^;{}=\r\n]+\([^;{}]*\)(?=\s*\{)')
        foreach ($method in $methods) {
            $body = Get-CSharpBlock $hostCode ([regex]::Escape($method.Value))
            $aliases = [regex]::Matches($body, '\b(\w+)\s*=\s*overlayHwndHost\s*\.\s*Handle\b')
            foreach ($alias in $aliases) {
                if ($body -match ('\bEnableWindow\s*\(\s*' + $alias.Groups[1].Value + '\b')) {
                    throw 'GlassCopy must never call EnableWindow on an alias for the overlay HWND.'
                }
            }
        }
    }

    $styles = [regex]::Match($window, '\bExStyle\s*=\s*([^\r\n}]+)').Groups[1].Value
    foreach ($style in 'WsExTransparent', 'WsExLayered', 'WsExNoActivate') {
        if ($styles -notmatch "\b$style\b") { throw "The overlay HWND is missing $style." }
    }
    if ($window -notmatch '\bSetLayeredWindowAttributes\s*\(\s*Handle\s*,\s*0\s*,\s*255\s*,\s*LwaAlpha\s*\)' -or
        $hostCode -notmatch '\bSetWinEventHook\s*\(\s*EventSystemForeground\s*,\s*EventSystemForeground\b') {
        throw 'The overlay HWND is missing layered alpha setup or foreground hook registration.'
    }
    Write-Output 'Native input safety checks passed.'
}

function Assert-BuildOutputsAvailable {
    $buildOutputs = @(
        (Join-Path $root 'native\bin\GlassCopy.exe')
        (Join-Path $root 'native\CopySensor.exe')
        (Join-Path $root 'release\GlassCopy-win-x64\GlassCopy.exe')
        (Join-Path $root 'release\GlassCopy-win-x64\CopySensor.exe')
    )
    $running = @(Get-Process -Name GlassCopy, CopySensor -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -in $buildOutputs })
    if ($running.Count -gt 0) {
        $paths = ($running | ForEach-Object { $_.Path }) -join ', '
        throw "Build outputs are in use. Exit the GlassCopy tray app and rerun the suite. Running build files: $paths"
    }
}

function Test-CopySensor {
    param([string]$Path, [ValidateSet('quit', 'EOF')][string]$Shutdown)

    $info = [System.Diagnostics.ProcessStartInfo]::new($Path)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = [System.Diagnostics.Process]::Start($info)
    try {
        $stderr = $process.StandardError.ReadToEndAsync()
        $readyLine = $process.StandardOutput.ReadLineAsync()
        if (!$readyLine.Wait(5000)) { throw "CopySensor ($Shutdown) timed out waiting for ready." }
        if ($null -eq $readyLine.Result) {
            throw "CopySensor ($Shutdown) closed stdout before ready. $($stderr.GetAwaiter().GetResult())"
        }
        $ready = $readyLine.Result | ConvertFrom-Json
        if ($ready.type -ne 'ready') { throw "CopySensor ($Shutdown) sent an unexpected ready message: $($readyLine.Result)" }
        $stdout = $process.StandardOutput.ReadToEndAsync()

        $process.StandardInput.WriteLine('{"type":"config","anyCopy":true}')
        $process.StandardInput.WriteLine('{"type":"config","anyCopy":false}')
        $process.StandardInput.Flush()
        if ($process.WaitForExit(100)) { throw "CopySensor ($Shutdown) exited after config. $($stderr.GetAwaiter().GetResult())" }

        $exitTimer = [System.Diagnostics.Stopwatch]::StartNew()
        if ($Shutdown -eq 'quit') {
            # Keep stdin open so EOF cannot mask a broken quit command.
            $process.StandardInput.WriteLine('{"type":"quit"}')
            $process.StandardInput.Flush()
        } else {
            $process.StandardInput.Close()
        }

        $remainingMs = [Math]::Max(0, 1500 - $exitTimer.ElapsedMilliseconds)
        if (!$process.WaitForExit([int]$remainingMs) -or $exitTimer.ElapsedMilliseconds -gt 1500) {
            throw "CopySensor ($Shutdown) did not exit within 1500 ms."
        }
        $exitMs = $exitTimer.ElapsedMilliseconds
        $errors = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0 -or $errors) {
            throw "CopySensor ($Shutdown) exited with code $($process.ExitCode). $errors"
        }
        $null = $stdout.GetAwaiter().GetResult()
        Write-Output "CopySensor passed ready, config and $Shutdown (exit in $exitMs ms)."
    }
    finally {
        if (!$process.HasExited) {
            $process.StandardInput.Close()
            if (!$process.WaitForExit(500)) {
                $process.Kill()
                $null = $process.WaitForExit(5000)
            }
        }
        $process.Dispose()
    }
}

function Test-OverlayDismissal {
    param([string]$HostPath)

    Add-Type -AssemblyName System.Windows.Forms, WindowsBase, PresentationFramework
    $assembly = [Reflection.Assembly]::LoadFrom($HostPath)
    $hostType = $assembly.GetType('GlassCopyHost', $true)
    $windowType = $assembly.GetType('OverlayHostWindow', $true)
    $instancePrivate = [Reflection.BindingFlags]'Instance, NonPublic'
    $hostInstance = $hostType.GetConstructor($instancePrivate, $null, [type[]]@([bool]), $null).Invoke(@($true))
    $factory = $windowType.GetMethod('CreateAsync')
    $visibility = $hostType.GetMethod('IsWindowVisible', [Reflection.BindingFlags]'Static, NonPublic')
    $show = $hostType.GetMethod('ShowOverlayTemporarily', $instancePrivate)
    $hide = $hostType.GetMethod('HideOverlayImmediately', $instancePrivate)
    $foreground = $hostType.GetMethod('OnForegroundChanged', $instancePrivate)

    $windowTask = $factory.Invoke($null, @(-32000, -32000, 1, 1))
    if (!$windowTask.Wait(5000)) { throw 'The overlay HWND failed to start.' }
    $window = $windowTask.Result
    try {
        $hostType.GetField('overlayHwndHost', $instancePrivate).SetValue($hostInstance, $window)
        foreach ($setting in @{ X = -32000; Y = -32000; W = 1; H = 1 }.GetEnumerator()) {
            $hostType.GetField("overlayPhys$($setting.Key)", $instancePrivate).SetValue($hostInstance, $setting.Value)
        }
        $hwnd = $window.Handle
        $timer = [System.Diagnostics.Stopwatch]::StartNew()
        $show.Invoke($hostInstance, @(5000))
        if (!$visibility.Invoke($null, @($hwnd))) { throw 'The watchdog probe overlay did not become visible.' }

        # Leave the caller without a dispatcher pump and extend the normal hide delay once.
        Start-Sleep -Milliseconds 700
        $show.Invoke($hostInstance, @(5000))
        # Allow scheduling jitter around the native timer without accepting a reset deadline.
        while ($visibility.Invoke($null, @($hwnd)) -and $timer.ElapsedMilliseconds -lt 1650) {
            Start-Sleep -Milliseconds 15
        }
        if ($visibility.Invoke($null, @($hwnd)) -or $timer.ElapsedMilliseconds -ge 1650) {
            throw 'The watchdog did not hide the overlay by its original deadline without the UI dispatcher.'
        }
        Write-Output "Overlay watchdog hid the HWND without a UI pump in $($timer.ElapsedMilliseconds) ms."

        $show.Invoke($hostInstance, @(5000))
        if (!$visibility.Invoke($null, @($hwnd))) { throw 'The foreground probe overlay did not become visible.' }
        $foreground.Invoke($hostInstance, @([IntPtr]::Zero, [uint32]3, [IntPtr]::Zero, 0, 0, [uint32]0, [uint32]0))
        if ($visibility.Invoke($null, @($hwnd))) { throw 'The foreground callback did not immediately hide the overlay.' }
        Write-Output 'Foreground callback hid the native overlay immediately.'
    }
    finally {
        $hide.Invoke($hostInstance, @())
        $window.Dispose()
    }
}

function Test-PortableArchive {
    param([string]$HostPath)

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    if (!('GlassCopyIconResources' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class GlassCopyIconResources
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern uint ExtractIconEx(string file, int index, IntPtr large, IntPtr small, uint count);
}
'@
    }

    $version = (Get-Item -LiteralPath $HostPath).VersionInfo.ProductVersion
    $zipPath = Join-Path $root "release\GlassCopy-v$version-win-x64.zip"
    $zip = Get-Item -LiteralPath $zipPath
    if ($zip.Length -ge 2MB) { throw "Portable archive exceeds the 2 MB limit: $($zip.Length) bytes." }

    $required = @(
        'GlassCopy.exe'
        'CopySensor.exe'
        'WebView2Loader.dll'
        'Microsoft.Web.WebView2.Core.dll'
        'Microsoft.Web.WebView2.Wpf.dll'
        'dist/overlay.html'
        'dist/settings.html'
    )
    $archive = [System.IO.Compression.ZipFile]::OpenRead($zip.FullName)
    $temp = Join-Path ([IO.Path]::GetTempPath()) ("GlassCopy-{0}.exe" -f [guid]::NewGuid())
    try {
        $entries = @{}
        foreach ($entry in $archive.Entries) {
            $entries[$entry.FullName.Replace('\', '/')] = $entry
        }
        foreach ($name in $required) {
            if (!$entries.ContainsKey($name) -or $entries[$name].Length -eq 0) {
                throw "Portable archive is missing $name or the entry is empty."
            }
        }

        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entries['GlassCopy.exe'], $temp)
        $groups = [GlassCopyIconResources]::ExtractIconEx($temp, -1, [IntPtr]::Zero, [IntPtr]::Zero, 0)
        if ($groups -eq 0 -or $groups -eq [uint32]::MaxValue) {
            throw 'The packaged GlassCopy.exe has no embedded icon group.'
        }
        if ((Get-Item -LiteralPath $temp).VersionInfo.ProductVersion -ne $version) {
            throw 'The packaged GlassCopy.exe has the wrong product version.'
        }
    }
    finally {
        $archive.Dispose()
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    }
    Write-Output "Portable archive passed contents, size, version and embedded icon checks ($($zip.Length) bytes)."
}

Push-Location -LiteralPath $root
try {
    Test-NativeInputSafety
    Write-Output 'Checking TypeScript.'
    & npx.cmd tsc --noEmit
    if ($LASTEXITCODE -ne 0) { throw "TypeScript type check failed ($LASTEXITCODE)." }

    Assert-BuildOutputsAvailable
    Write-Output 'Building the Windows portable release.'
    & npm.cmd run package:win
    if ($LASTEXITCODE -ne 0) { throw "Portable build failed ($LASTEXITCODE). Check the build log for locked files or compiler errors." }

    $sensor = Join-Path $root 'native\CopySensor.exe'
    Test-CopySensor $sensor 'quit'
    Test-CopySensor $sensor 'EOF'
    $nativeHost = Join-Path $root 'native\bin\GlassCopy.exe'
    Test-OverlayDismissal $nativeHost
    Test-PortableArchive $nativeHost

    Write-Output 'Testing glassPath geometry.'
    @'
const assert = require('node:assert/strict');
const fs = require('node:fs');
const test = require('node:test');
const ts = require('typescript');

const fileName = 'src/overlay/glassPath.ts';
const { outputText } = ts.transpileModule(fs.readFileSync(fileName, 'utf8'), {
  fileName,
  compilerOptions: { module: ts.ModuleKind.CommonJS, target: ts.ScriptTarget.ES2022 },
});
const glassPath = { exports: {} };
new Function('exports', outputText)(glassPath.exports);
const { buildIrregularGlassShapes } = glassPath.exports;

// The quadratic control points are the vertices of the unrounded contour.
function vertices({ path }) {
  return [...path.matchAll(/Q (-?[\d.]+) (-?[\d.]+) [-\d.]+ [-\d.]+/g)]
    .map(([, x, y]) => [Number(x), Number(y)]);
}

test('rounds a single-line rectangle', () => {
  const rect = { x: 12, y: 34, w: 100, h: 24 };
  const [shape, ...remaining] = buildIrregularGlassShapes([rect]);
  assert.equal(remaining.length, 0);
  assert.deepEqual(shape.bounds, rect);
  assert.deepEqual(vertices(shape), [[0, 0], [100, 0], [100, 24], [0, 24]]);
  assert.match(shape.path, /^M 0\.0 10\.0 Q 0\.0 0\.0 10\.0 0\.0 .+ Z$/);
});

test('bridges line gaps and retains the irregular stair-step outline', () => {
  const shapes = buildIrregularGlassShapes([
    { x: 56, y: 68, w: 62, h: 18 },
    { x: 10, y: 20, w: 100, h: 18 },
    { x: 30, y: 44, w: 120, h: 18 },
  ]);
  assert.equal(shapes.length, 1);
  assert.deepEqual(shapes[0].bounds, { x: 10, y: 20, w: 140, h: 66 });
  assert.deepEqual(vertices(shapes[0]), [
    [0, 0], [100, 0], [100, 20], [140, 20], [140, 46], [108, 46],
    [108, 66], [46, 66], [46, 46], [20, 46], [20, 22], [0, 22],
  ]);
});

test('retains negative monitor coordinates and normalizes the local path', () => {
  const positive = buildIrregularGlassShapes([{ x: 40, y: 32, w: 90, h: 19 }]);
  const negative = buildIrregularGlassShapes([{ x: -1840, y: -132, w: 90, h: 19 }]);
  assert.equal(negative.length, 1);
  assert.deepEqual(negative[0].bounds, { x: -1840, y: -132, w: 90, h: 19 });
  assert.equal(negative[0].path, positive[0].path);
});

test('excludes the interior hole contour from the returned shapes', () => {
  const shapes = buildIrregularGlassShapes([
    { x: 0, y: 0, w: 100, h: 20 },
    { x: 0, y: 80, w: 100, h: 20 },
    { x: 0, y: 20, w: 20, h: 60 },
    { x: 80, y: 20, w: 20, h: 60 },
  ]);
  assert.equal(shapes.length, 1);
  assert.deepEqual(shapes[0].bounds, { x: 0, y: 0, w: 100, h: 100 });
  assert.deepEqual(vertices(shapes[0]), [[0, 0], [100, 0], [100, 100], [0, 100]]);
});
'@ | & node -
    if ($LASTEXITCODE -ne 0) { throw "glassPath tests failed ($LASTEXITCODE)." }

    Write-Output 'All GlassCopy tests passed.'
}
finally {
    Pop-Location
}

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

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

        if ($Shutdown -eq 'quit') {
            # Keep stdin open so EOF cannot mask a broken quit command.
            $process.StandardInput.WriteLine('{"type":"quit"}')
            $process.StandardInput.Flush()
        } else {
            $process.StandardInput.Close()
        }

        if (!$process.WaitForExit(5000)) { throw "CopySensor ($Shutdown) did not exit." }
        $errors = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0 -or $errors) {
            throw "CopySensor ($Shutdown) exited with code $($process.ExitCode). $errors"
        }
        $null = $stdout.GetAwaiter().GetResult()
        Write-Output "CopySensor passed ready, config and $Shutdown."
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
    Test-PortableArchive (Join-Path $root 'native\bin\GlassCopy.exe')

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

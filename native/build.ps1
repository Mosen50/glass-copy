$ErrorActionPreference = 'Stop'

$framework = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$source = Join-Path $PSScriptRoot 'CopySensor.cs'
$output = Join-Path $PSScriptRoot 'CopySensor.exe'
$assemblies = @(
    'WPF\UIAutomationClient.dll'
    'WPF\UIAutomationTypes.dll'
    'WPF\WindowsBase.dll'
    'System.Windows.Forms.dll'
    'System.Drawing.dll'
)
$references = foreach ($assembly in $assemblies) {
    '/reference:' + (Join-Path $framework $assembly)
}

& $compiler /nologo /langversion:5 /platform:x64 /target:exe /optimize+ /warn:4 /warnaserror "/out:$output" $references $source
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

Write-Output "Built $output"

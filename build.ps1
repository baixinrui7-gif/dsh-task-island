#requires -Version 5.1
<#
  Build widget/hud.exe with the .NET Framework 4.x C# compiler.
  Run from any directory:  powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
#>
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
$wpf = Join-Path $framework 'WPF'
if (-not (Test-Path -LiteralPath $csc)) {
    throw "csc.exe not found. Install .NET Framework 4.x (or use Visual Studio) first: $csc"
}
$out = Join-Path $root 'widget\hud.exe'
$sources = @(
    (Join-Path $root 'widget\Hud.cs'),
    (Join-Path $root 'widget\DoubaoUia.cs')
)
$references = @(
    (Join-Path $wpf 'PresentationFramework.dll'),
    (Join-Path $wpf 'PresentationCore.dll'),
    (Join-Path $wpf 'WindowsBase.dll'),
    (Join-Path $wpf 'UIAutomationClient.dll'),
    (Join-Path $wpf 'UIAutomationTypes.dll'),
    (Join-Path $framework 'System.Xaml.dll'),
    (Join-Path $framework 'System.Web.Extensions.dll'),
    (Join-Path $framework 'System.Net.Http.dll')
)
foreach ($reference in $references) {
    if (-not (Test-Path -LiteralPath $reference)) { throw "Required assembly missing: $reference" }
}
$arguments = @('/nologo', '/codepage:65001', '/target:winexe', "/out:$out")
foreach ($reference in $references) { $arguments += "/r:$reference" }
$arguments += $sources
& $csc @arguments
if ($LASTEXITCODE -ne 0) { throw "C# build failed with exit code $LASTEXITCODE" }
Write-Host "Built $out"

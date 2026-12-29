#requires -Version 5.1
<#
  Manual fallback: start the standalone local bridge + widget without the DSH
  profile entry. Normal installs get the bridge from DSH's own Host plugin.
#>
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$candidates = @()
$nodeCommand = Get-Command node -ErrorAction SilentlyContinue
if ($nodeCommand) { $candidates += $nodeCommand.Source }
if ($env:DSH_HOME) { $candidates += (Join-Path $env:DSH_HOME 'dsh-runtimes\dsh-primary-runtime\dependencies\node\bin\node.exe') }
$candidates += (Join-Path $env:USERPROFILE '.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\node\bin\node.exe')
$candidates += 'C:\Program Files\nodejs\node.exe'
$node = $null
foreach ($candidate in $candidates) {
    if ($candidate -and (Test-Path -LiteralPath $candidate)) { $node = $candidate; break }
}
if (-not $node) { throw 'Node.js 20+ not found. Install Node.js or pass the DSH runtime path in DSH_HOME.' }
$script = Join-Path $root 'standalone.mjs'
Start-Process -FilePath $node -ArgumentList @($script) -WindowStyle Hidden | Out-Null
Write-Host 'AI Task Island bridge started in the background (widget will appear after activity or start manually).'

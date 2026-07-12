#requires -Version 7.0
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$plugin = Get-Content -Raw -LiteralPath (Join-Path $root 'src/FarmTogether2.AutoModRangeMod/Plugin.cs')
$required = @(
    'bool autoTractor = player\.State == Player\.PlayerState\.AutoTractor;',
    'bool manualTractor = player\.UsingVehicle && !autoTractor;',
    'if \(!autoTractor && !manualTractor\) return;',
    'if \(isRecycle\) return;',
    'FenceClear\(',
    'BarrierRoutable\(',
    'nameof\(ReDoAutoTractor_Patch\)'
)

foreach ($pattern in $required) {
    if ($plugin -notmatch $pattern) {
        throw "Missing guard contract: $pattern"
    }
}

if ($plugin -match 'Player\.SkipWorkThrottle\s*=') {
    throw 'AutoModRange must not mutate SkipWorkThrottle.'
}

Write-Output '[automodrange-regression-guards] OK'

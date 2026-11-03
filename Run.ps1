param([Parameter(ValueFromRemainingArguments = $true)][string[]]$AppArguments)
$ErrorActionPreference = 'Stop'
$manifest = Join-Path $PSScriptRoot 'artifacts\current-build.txt'
$executable = Join-Path $PSScriptRoot 'artifacts\Sol.Visual\Sol.Visual.exe'
if (Test-Path -LiteralPath $manifest) {
    $candidate = (Get-Content -LiteralPath $manifest -Raw -Encoding UTF8).Trim()
    if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { $executable = $candidate }
}
if (!(Test-Path -LiteralPath $executable -PathType Leaf)) {
    & (Join-Path $PSScriptRoot 'Build.ps1')
    $executable = (Get-Content -LiteralPath $manifest -Raw -Encoding UTF8).Trim()
}
& $executable @AppArguments

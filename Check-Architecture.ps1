$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'src\Sol.Visual'
$boundaries = @(
    @{ Path = 'Features\Rules'; Forbidden = '\bMainWindow\b|\bSol\.Visual\.Demo\b|\bApp\.Main\b' },
    @{ Path = 'Shared'; Forbidden = '\bMainWindow\b|\bSol\.Visual\.(Demo|Features)\b|\bApp\.Main\b' }
)
foreach ($boundary in $boundaries) {
    $directory = Join-Path $source $boundary.Path
    if (!(Test-Path -LiteralPath $directory)) { throw ('Missing architecture boundary: ' + $directory) }
    foreach ($file in Get-ChildItem -LiteralPath $directory -Recurse -File -Filter '*.cs') {
        if ((Get-Content -LiteralPath $file.FullName -Raw) -match $boundary.Forbidden) {
            throw ('Forbidden dependency in architecture boundary: ' + $file.FullName)
        }
    }
}
Write-Host 'PASS: rules list and shared UI helpers do not depend on the shell or demo implementation.'

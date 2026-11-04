$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'src\Sol.Visual'
$boundaries = @(
    @{ Path = 'Features\Rules'; Forbidden = '\bMainWindow\b|\bSol\.Presentation\.ShellViewModel\b|\bApp\.Main\b' },
    @{ Path = 'Features\Diagnostics'; Forbidden = '\bMainWindow\b|\bSol\.(Infrastructure|Presentation\.ShellViewModel)\b|\bApp\.Main\b' },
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

$core = Join-Path $PSScriptRoot 'src\Sol.Core'
if ((Get-Content -LiteralPath (Join-Path $core 'Sol.Core.csproj') -Raw) -match 'ProjectReference|PackageReference|UseWinUI') {
    throw 'Core must remain independent of UI and infrastructure packages.'
}
foreach ($file in Get-ChildItem -LiteralPath $core -Recurse -File -Filter '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }) {
    if ((Get-Content -LiteralPath $file.FullName -Raw) -match 'using (Microsoft.UI|Sol.Visual|Sol.Infrastructure)|HttpClient|Process\.Start|Registry\.') {
        throw ('Forbidden dependency in core: ' + $file.FullName)
    }
}
Write-Host 'PASS: core is independent of UI, system operations and transport implementations.'

$presentation = Join-Path $PSScriptRoot 'src\Sol.Presentation'
[xml]$presentationProject = Get-Content -LiteralPath (Join-Path $presentation 'Sol.Presentation.csproj') -Raw
foreach ($reference in $presentationProject.Project.ItemGroup.ProjectReference) {
    if ($reference -and $reference.Include -ne '..\Sol.Core\Sol.Core.csproj') { throw 'Presentation may reference only Core.' }
}
foreach ($file in Get-ChildItem -LiteralPath $presentation -Recurse -File -Filter '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }) {
    if ((Get-Content -LiteralPath $file.FullName -Raw) -match 'using (Microsoft.UI|Sol.Visual|Sol.Infrastructure)|HttpClient|Process\.Start|Registry\.') {
        throw ('Forbidden dependency in presentation: ' + $file.FullName)
    }
}
Write-Host 'PASS: presentation is independent of WinUI and system adapters.'

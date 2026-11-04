$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'src\Sol.Visual'
$project = Get-Content -LiteralPath (Join-Path $source 'Sol.Visual.csproj') -Raw
[xml]$projectXml = $project
$allowed = @('..\Sol.Core\Sol.Core.csproj', '..\Sol.Infrastructure\Sol.Infrastructure.csproj', '..\Sol.Presentation\Sol.Presentation.csproj')
foreach ($reference in $projectXml.Project.ItemGroup.ProjectReference) {
    if ($reference -and $reference.Include -notin $allowed) { throw ('Unexpected UI project reference: ' + $reference.Include) }
}
$files = Get-ChildItem -LiteralPath $source -Recurse -File -Filter '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
foreach ($file in $files) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    if ($text -match 'using Sol\.(Desktop|Agent)|HttpClient|TcpClient|UdpClient|NamedPipeClient|Process\.Start|Microsoft\.Data\.Sqlite|Registry\.') {
        throw ('Backend dependency in visual source: ' + $file.FullName)
    }
}
Write-Host 'PASS: UI contains no direct networking, process, database or registry access; only approved foundation references.'

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot 'src\Sol.Visual'
$project = Get-Content -LiteralPath (Join-Path $source 'Sol.Visual.csproj') -Raw
if ($project -match 'ProjectReference|Compile\s+Include=|\.\.\\') { throw 'The visual project must build independently.' }
$files = Get-ChildItem -LiteralPath $source -Recurse -File -Filter '*.cs' | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' }
foreach ($file in $files) {
    $text = Get-Content -LiteralPath $file.FullName -Raw
    if ($text -match 'using Sol\.(Core|Desktop|Agent)|HttpClient|TcpClient|UdpClient|NamedPipeClient|Process\.Start|Microsoft\.Data\.Sqlite|Registry\.') {
        throw ('Backend dependency in visual source: ' + $file.FullName)
    }
}
Write-Host 'PASS: independent WinUI project; no SOL backend, networking, processes, database or registry access.'

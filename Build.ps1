param()
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\Sol.Visual\Sol.Visual.csproj'
$destination = Join-Path $PSScriptRoot 'artifacts\Sol.Visual'
& (Join-Path $PSScriptRoot 'Check-Isolation.ps1')
& (Join-Path $PSScriptRoot 'Check-Architecture.ps1')
dotnet publish $project -c Release -r win-x64 --self-contained true -o $destination --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw 'Visual project publish failed.' }
foreach ($name in @('Sol.Visual.exe','Sol.Visual.dll','Sol.Visual.pri')) {
    if (!(Test-Path -LiteralPath (Join-Path $destination $name))) { throw "Missing visual output: $name" }
}
foreach ($name in @('Sol.Core.dll','Sol.Agent.exe','xray.exe','winws2.exe','mihomo.exe','wintun.dll','SQLitePCLRaw.core.dll')) {
    if (Test-Path -LiteralPath (Join-Path $destination $name)) { throw "Backend component found in visual distribution: $name" }
}
Write-Host ('Ready: ' + (Join-Path $destination 'Sol.Visual.exe'))

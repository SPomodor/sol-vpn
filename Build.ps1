param([string]$OutputDirectory = "artifacts\Sol.Visual")
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'src\Sol.Visual\Sol.Visual.csproj'
$destination = if ([System.IO.Path]::IsPathRooted($OutputDirectory)) {
    [System.IO.Path]::GetFullPath($OutputDirectory)
} else {
    [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot $OutputDirectory))
}
& (Join-Path $PSScriptRoot 'Check-Isolation.ps1')
& (Join-Path $PSScriptRoot 'Check-Architecture.ps1')
& (Join-Path $PSScriptRoot 'Setup-Engines.ps1')
& (Join-Path $PSScriptRoot 'Setup-Zapret.ps1')
dotnet publish $project -c Release -r win-x64 --self-contained true -o $destination --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw 'Visual project publish failed.' }
foreach ($name in @('Sol.Visual.exe','Sol.Visual.dll','Sol.Visual.pri')) {
    if (!(Test-Path -LiteralPath (Join-Path $destination $name))) { throw "Missing visual output: $name" }
}
foreach ($name in @('sol.ico', 'sol.png')) {
    if (!(Test-Path -LiteralPath (Join-Path $destination "Assets\$name"))) { throw "Missing application icon: $name" }
}
foreach ($name in @('Sol.Agent.exe','xray.exe','winws2.exe','mihomo.exe','wintun.dll','SQLitePCLRaw.core.dll')) {
    if (Test-Path -LiteralPath (Join-Path $destination $name)) { throw "Backend component found in visual distribution: $name" }
}
$agentDirectory = Join-Path $destination 'agent'
dotnet publish (Join-Path $PSScriptRoot 'src\Sol.Agent\Sol.Agent.csproj') -c Release -r win-x64 --self-contained true -o $agentDirectory --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw 'Agent publish failed.' }
$executable = Join-Path $destination 'Sol.Visual.exe'
$engineDirectory = Join-Path $destination 'engines'
$null = New-Item -ItemType Directory -Path $engineDirectory -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'artifacts\engines\mihomo\mihomo.exe') -Destination (Join-Path $engineDirectory 'mihomo.exe') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'engines\mihomo.json') -Destination $engineDirectory -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'engines\LICENSE.mihomo.txt') -Destination $engineDirectory -Force
$zapretDirectory = Join-Path $engineDirectory 'zapret2'
$null = New-Item -ItemType Directory -Path $zapretDirectory -Force
Copy-Item -Path (Join-Path $PSScriptRoot 'artifacts\engines\zapret2\*') -Destination $zapretDirectory -Recurse -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'engines\zapret2.json') -Destination $engineDirectory -Force
Copy-Item -LiteralPath $engineDirectory -Destination $agentDirectory -Recurse -Force
$licenseDirectory = Join-Path $destination 'licenses'
$null = New-Item -ItemType Directory -Path $licenseDirectory -Force
Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'src\Sol.Infrastructure\Community') -Filter '*LICENSE.txt' -File | Copy-Item -Destination $licenseDirectory -Force
$manifestDirectory = Join-Path $PSScriptRoot 'artifacts'
$null = New-Item -ItemType Directory -Path $manifestDirectory -Force
[System.IO.File]::WriteAllText((Join-Path $manifestDirectory 'current-build.txt'), $executable, [System.Text.Encoding]::UTF8)
Write-Host ('Ready: ' + $executable)

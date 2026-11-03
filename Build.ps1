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
dotnet publish $project -c Release -r win-x64 --self-contained true -o $destination --verbosity quiet
if ($LASTEXITCODE -ne 0) { throw 'Visual project publish failed.' }
foreach ($name in @('Sol.Visual.exe','Sol.Visual.dll','Sol.Visual.pri')) {
    if (!(Test-Path -LiteralPath (Join-Path $destination $name))) { throw "Missing visual output: $name" }
}
foreach ($name in @('Sol.Agent.exe','xray.exe','winws2.exe','mihomo.exe','wintun.dll','SQLitePCLRaw.core.dll')) {
    if (Test-Path -LiteralPath (Join-Path $destination $name)) { throw "Backend component found in visual distribution: $name" }
}
$executable = Join-Path $destination 'Sol.Visual.exe'
$manifestDirectory = Join-Path $PSScriptRoot 'artifacts'
$null = New-Item -ItemType Directory -Path $manifestDirectory -Force
[System.IO.File]::WriteAllText((Join-Path $manifestDirectory 'current-build.txt'), $executable, [System.Text.Encoding]::UTF8)
Write-Host ('Ready: ' + $executable)

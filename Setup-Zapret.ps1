$ErrorActionPreference = 'Stop'
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'engines\zapret2.json') -Raw | ConvertFrom-Json
$destination = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'artifacts\engines\zapret2'))
foreach ($entry in $manifest.files) {
    if ($entry.file -notmatch '^[a-zA-Z0-9_.-]+(/[a-zA-Z0-9_.-]+)*$' -or $entry.file.Contains('..')) { throw 'Invalid zapret asset path.' }
    $target = Join-Path $destination $entry.file
    if ((Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -eq $entry.sha256) { continue }
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force
    $temporary = $target + '.' + [Guid]::NewGuid().ToString('N') + '.download'
    try {
        if ($entry.bundled) {
            Copy-Item -LiteralPath (Join-Path (Join-Path $PSScriptRoot 'engines') $entry.bundled) -Destination $temporary
        } else {
            if ($entry.url -notmatch '^https://raw\.githubusercontent\.com/(bol-van/(zapret2|zapret-win-bundle)|TheFirstNoob/Zapret-2-GUI|Flowseal/zapret-discord-youtube)/[a-f0-9]{40}/') { throw 'Unpinned zapret source.' }
            Invoke-WebRequest -UseBasicParsing -Uri $entry.url -OutFile $temporary -TimeoutSec 60
        }
        if ((Get-FileHash -LiteralPath $temporary -Algorithm SHA256).Hash -ne $entry.sha256) { throw ('Zapret SHA256 mismatch: ' + $entry.file) }
        if (Test-Path -LiteralPath $target) { [IO.File]::Replace($temporary, $target, [System.Management.Automation.Language.NullString]::Value) }
        else { [IO.File]::Move($temporary, $target) }
    } finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force } }
}
Write-Host ('Verified zapret2 assets: ' + $manifest.files.Count + '. No process or driver started.')

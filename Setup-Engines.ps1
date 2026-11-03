$ErrorActionPreference = 'Stop'
$metadata = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'engines\mihomo.json') -Raw | ConvertFrom-Json
$destination = Join-Path $PSScriptRoot 'artifacts\engines\mihomo'
$null = New-Item -ItemType Directory -Path $destination -Force
$executable = Join-Path $destination 'mihomo.exe'
if ((Test-Path -LiteralPath $executable) -and ((Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash -eq $metadata.executableSha256)) {
    Write-Host ('Verified engine: ' + $executable)
    return
}
$archive = Join-Path $destination 'download.zip'
Invoke-WebRequest -Uri $metadata.url -OutFile $archive -UseBasicParsing
if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $metadata.archiveSha256) { throw 'Mihomo archive checksum mismatch.' }
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [System.IO.Compression.ZipFile]::OpenRead($archive)
try {
    $entry = $zip.GetEntry($metadata.entry)
    if (!$entry) { throw 'Mihomo archive entry missing.' }
    [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $executable, $true)
} finally { $zip.Dispose() }
if ((Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash -ne $metadata.executableSha256) { throw 'Mihomo executable checksum mismatch.' }
Remove-Item -LiteralPath $archive
Write-Host ('Verified engine: ' + $executable)

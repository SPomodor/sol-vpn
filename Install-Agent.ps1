param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$build = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'artifacts\current-build.txt') -Raw).Trim()
$agent = if ($Uninstall) { Join-Path $env:ProgramFiles 'SOL\Agent\Sol.Agent.exe' } else { Join-Path (Split-Path $build) 'agent\Sol.Agent.exe' }
if (!(Test-Path -LiteralPath $agent)) { throw 'Agent package is missing. Run Build.ps1 first.' }
$identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
$arguments = if ($Uninstall) { @('--uninstall') } else { @('--install', $identity.User.Value) }
$process = Start-Process -FilePath $agent -ArgumentList $arguments -Verb RunAs -WindowStyle Hidden -PassThru -Wait
if ($process.ExitCode -ne 0) { throw 'Agent operation failed. See %TEMP%\SOL-Agent-install.log.' }
Get-Service -Name 'SOL.Agent' -ErrorAction SilentlyContinue | Select-Object Name,Status,StartType

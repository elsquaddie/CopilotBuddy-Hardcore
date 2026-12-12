[CmdletBinding()]
param([switch]$ConfigureOnly, [ValidateRange(1,12)][int]$Jobs = 6)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/native-lab.ps1"
$mode = if ($ConfigureOnly) { 'configure' } else { 'build' }
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
Invoke-LabWsl -Script 'build-playerbots.sh' -LabArguments @($LabLinux, $mode, "$Jobs") 2>&1 |
    Tee-Object -FilePath (Join-Path $LabLog "build-playerbots-$mode-$stamp.log")

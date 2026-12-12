[CmdletBinding()]
param([switch]$Playerbots)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/server/native-lab.ps1"
$variant = if ($Playerbots) { 'playerbots' } else { 'baseline' }
Invoke-LabWsl -Script 'server-native.sh' -LabArguments @('stop', 'world', $variant)

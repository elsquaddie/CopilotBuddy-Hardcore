[CmdletBinding()]
param([Parameter(Mandatory)][ValidateRange(1,100)][int]$Speed)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/server/native-lab.ps1"
Invoke-LabWsl -Script 'simulation-speed.sh' -LabArguments @("$Speed")

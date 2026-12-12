[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/native-lab.ps1"
$record = Get-LabDistro
if (!$record) { throw 'The dedicated E: WSL distribution is not registered.' }
"distro=$LabDistro"
'dataDrive=E:'
Invoke-LabWsl -Script 'status-native.sh'

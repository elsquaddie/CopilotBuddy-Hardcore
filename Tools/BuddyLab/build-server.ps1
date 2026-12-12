[CmdletBinding()]
param([switch]$Provision, [ValidateRange(1,12)][int]$Jobs = 6, [switch]$ToolsOnly)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/server/native-lab.ps1"
$savedTemp = $env:TEMP
$savedTmp = $env:TMP
New-Item -ItemType Directory -Force -Path $LabDownload, $LabLog | Out-Null
try {
    $env:TEMP = $LabDownload
    $env:TMP = $LabDownload
    if ($Provision) { Install-LabDistro }
    $mode = if ($ToolsOnly) { 'tools' } else { 'full' }
    $setup = if ($Provision) { 'provision' } else { 'existing' }
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
    $logPath = Join-Path $LabLog "build-$mode-$stamp.log"
    Invoke-LabWsl -Script 'build-native.sh' -LabArguments @($LabLinux, "$Jobs", $setup, $mode) 2>&1 |
        Tee-Object -FilePath $logPath
} finally {
    $env:TEMP = $savedTemp
    $env:TMP = $savedTmp
}

[CmdletBinding()]
param([switch]$FullMmaps, [switch]$CollisionOnly, [ValidateRange(1,12)][int]$Jobs = 4)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/native-lab.ps1"
$mode = if ($FullMmaps) { 'full' } else { 'camp-narache' }
$manifest = Get-Content -Raw -LiteralPath (Join-Path $LabRoot 'clients/client-manifest.json') | ConvertFrom-Json
if ($manifest.version -ne '3.3.5.12340' -or !$manifest.verifiedSha256ForAllAssets) {
    throw 'The isolated local client manifest must verify WoW build 12340 before extraction.'
}
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
if ($CollisionOnly) {
    if ($FullMmaps) { throw 'CollisionOnly and FullMmaps are separate extraction modes.' }
    Invoke-LabWsl -Script 'extract-collision.sh' -LabArguments @($LabLinux) 2>&1 |
        Tee-Object -FilePath (Join-Path $LabLog "assets-collision-$stamp.log")
    return
}
Invoke-LabWsl -Script 'extract-assets.sh' -LabArguments @($LabLinux, $mode, "$Jobs") 2>&1 |
    Tee-Object -FilePath (Join-Path $LabLog "assets-$mode-$stamp.log")

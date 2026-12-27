# Read only. Module IDs refer to loaded assemblies, including byte-array loads by the host.
[CmdletBinding()]
param([switch]$SourceOnly,[object]$Snapshot,[switch]$Observer,[ValidateNotNullOrEmpty()][string]$ExpectedSession)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$release=Get-Content -LiteralPath "$PSScriptRoot/FieldRelease.json" -Raw | ConvertFrom-Json
if($release.Schema -cne 'Circle01' -or $release.Decisions -ne 3 -or
    $release.Id -cne "Circle01-$($release.Player.Hash.Substring(0,8))-$($release.Bridge.Hash.Substring(0,8))"){
    throw 'Неизвестная версия телеметрии BuddyLab'
}
if(Test-Path -LiteralPath "$root/builds/pending-field/pending.json"){throw 'Есть другое обновление в очереди. Сначала сверь версии между сеансами.'}
function Assert-FieldFile([string]$Relative,[string]$Hash) {
    if((Get-FileHash -LiteralPath (Join-Path $root $Relative) -Algorithm SHA256).Hash -cne $Hash){
        throw "Несогласованная сборка BuddyLab. Проверь $Relative"
    }
}
Assert-FieldFile 'agent/Player/bin/Release/net10.0/Player.dll' $release.Player.Hash
Assert-FieldFile 'agent/Bridge/bin/Release/net10.0-windows/BuddyLab.Adapter.dll' $release.Bridge.Hash
Assert-FieldFile 'agent/DecisionTests/bin/Release/net10.0/Player.dll' $release.Player.Hash
Assert-FieldFile 'agent/DecisionTests/bin/Release/net10.0/DecisionTests.dll' $release.Reviewer
Assert-FieldFile 'datasets/world-index/plain-melee-v1.json' $release.Melee
Assert-FieldFile 'datasets/world-index/combat-profiles-v1.json' $release.Combat
Assert-FieldFile 'datasets/world-index/assistance-v1.json' $release.Assistance
foreach($name in 'R01Report','R01Trace','R01Input','R01Effect','R01Evidence'){
    Assert-FieldFile "agent/$name.mjs" $release.Analysis.$name
}
if(!$SourceOnly){Assert-FieldFile 'builds/agent-client/Bots/BuddyLab.Adapter.dll' $release.Bridge.Hash}
function Assert-FieldStamp($Stamp,[string]$Name,$ExpectedPid,$Module) {
    if(!$Stamp){throw "Нет подтверждения $Name в этом кадре"}
    if($ExpectedPid -le 0 -or $Stamp.Pid -ne $ExpectedPid){throw "$Name Pid не совпадает"}
    if($Stamp.Schema -cne $release.Schema){throw "$Name Schema не совпадает"}
    if($Stamp.Module -ne $Module){throw "$Name Module не совпадает"}
}
if($ExpectedSession -and (!$Snapshot -or $Snapshot.session -cne $ExpectedSession)){
    throw 'Кадр не относится к ожидаемому сеансу'
}
if($Snapshot){
    $age=([DateTimeOffset]::UtcNow-[DateTimeOffset]$Snapshot.utc).TotalSeconds
    $hostPath=Join-Path $root 'builds\agent-client\CopilotBuddy.exe'
    if($age -lt 0 -or $age -ge 3 -or !$Snapshot.session -or $Snapshot.hostPath -ne $hostPath){
        throw 'Не подтверждены свежий кадр и путь хоста'
    }
    Assert-FieldStamp $Snapshot.bridgeBuild Bridge $Snapshot.hostPid $release.Bridge.Module
    if($Observer){
        if($Snapshot.mode -ne 'observe'){throw 'Ожидался наблюдатель'}
    } else {
        if($Snapshot.mode -ne 'f31'){throw 'Ожидался активный режим f31'}
        Assert-FieldStamp $Snapshot.answer.PlayerBuild Player $Snapshot.playerPid $release.Player.Module
    }
}
$release.Id

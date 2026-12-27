# Read only. Module IDs refer to loaded assemblies, including byte-array loads by the host.
[CmdletBinding()]
param([switch]$SourceOnly,[object]$Snapshot,[switch]$Observer)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$release=Get-Content -LiteralPath "$PSScriptRoot/FieldRelease.json" -Raw | ConvertFrom-Json
if($release.Schema -cne 'R01.1' -or !$release.Id){throw 'Неизвестная версия телеметрии BuddyLab'}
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
if(!$SourceOnly){Assert-FieldFile 'builds/agent-client/Bots/BuddyLab.Adapter.dll' $release.Bridge.Hash}
if($Snapshot){
    $age=([DateTimeOffset]::UtcNow-[DateTimeOffset]$Snapshot.utc).TotalSeconds
    $hostPath=Join-Path $root 'builds\agent-client\CopilotBuddy.exe'
    if($age -lt 0 -or $age -ge 3 -or !$Snapshot.session -or $Snapshot.hostPath -ne $hostPath -or
       $Snapshot.hostPid -le 0 -or $Snapshot.bridgeBuild.Pid -ne $Snapshot.hostPid -or
       $Snapshot.bridgeBuild.Schema -cne $release.Schema -or $Snapshot.bridgeBuild.Module -ne $release.Bridge.Module){
        throw 'Не подтверждены свежий кадр и версия работающего адаптера'
    }
    if($Observer){
        if($Snapshot.mode -ne 'observe'){throw 'Ожидался наблюдатель'}
    } else {
        $player=$Snapshot.answer.PlayerBuild
        if($Snapshot.mode -ne 'f31' -or $Snapshot.playerPid -le 0 -or $player.Pid -ne $Snapshot.playerPid -or
            $player.Schema -cne $release.Schema -or $player.Module -ne $release.Player.Module){
            throw 'Не подтверждены версия работающего Player и схема ответа'
        }
    }
}
$release.Id

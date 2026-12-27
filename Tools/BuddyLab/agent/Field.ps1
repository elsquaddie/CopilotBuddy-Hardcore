[CmdletBinding()]
param(
    [Parameter(Position=0)]
    [ValidateSet('Play','Build','Index','Stage','Open','Observe','Close','Restart','Status','Preview','Scout','Hunt','Pair','Rite','Camp','Village','Home','Guard','Level','Auto','F31','Stop','Practice','Replay','Ravine','Review','Learn','Expedition','Lifts','Recheck')]
    [string]$Mode='Status',
    [ValidateRange(1,3600)][int]$Seconds=20,
    [string]$BuddyHome='E:\CopilotBuddy-Playerbots-External-Test',
    [switch]$LabClient,
    [switch]$ExternalClient,
    [switch]$WaitForCamp,
    [ValidatePattern('^[0-9a-f]{32}$')][string]$PreviousSession,
    [ValidateRange(1,10000)][int]$Runs=1,
    [ValidateRange(0,2147483647)][int]$Seed=1201,
    [ValidateSet(0,1,5,10,100)][int]$Rate=0,
    [ValidateRange(1,4)][int]$Workers=1,
    [ValidateRange(5,60)][int]$Hz=20,
    [string]$Scenario='starter',
    [string]$Report,
    [string]$TransportFile
)
$ErrorActionPreference='Stop'
$lab=Split-Path -Parent $PSScriptRoot
$work=Join-Path $lab 'builds\agent-client'
$data=Join-Path $lab 'datasets\agent'
$dotnet=Join-Path $lab 'tools\dotnet-win-x64\dotnet.exe'
$adapter=Join-Path $PSScriptRoot 'Bridge\bin\Release\net10.0-windows\BuddyLab.Adapter.dll'
$player=Join-Path $PSScriptRoot 'Player\bin\Release\net10.0\Player.dll'
$env:BUDDYLAB_ROOT=$lab
$env:BUDDYLAB_MAPS=Join-Path $BuddyHome 'mmaps'
$env:DOTNET_CLI_HOME=Join-Path $lab 'tools\dotnet-home-navprobe'
$env:DOTNET_NOLOGO='1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$ownerFile=Join-Path $data 'field-host.json'
$stateFile=Join-Path $data 'current.json'
$hostExe=Join-Path $work 'CopilotBuddy.exe'
$playSession=$null
$continuous=$false
if($Mode -eq 'Level' -and $Seconds -gt 900){throw 'Level cannot exceed 900 seconds'}
if($Mode -eq 'Level' -and !$PSBoundParameters.ContainsKey('Seconds')){$Seconds=600}
if($Mode -in 'Village','Home','Guard' -and !$PSBoundParameters.ContainsKey('Seconds')){$Seconds=180}
if($Mode -notin 'Level','Expedition' -and $Seconds -gt 180){throw 'Only Level and Expedition support runs above 180 seconds'}
function Assert-FieldClientReady($Game) {
    $Game.Refresh()
    if($Game.HasExited -or !$Game.Responding){throw 'Game is not responding'}
    # The fatal error dialog can keep Wow.exe responsive long after the
    # world stopped. Only consider reports from this installation and run.
    $errors=Join-Path (Split-Path -Parent $Game.Path) 'Errors'
    if(!(Test-Path -LiteralPath $errors -PathType Container)){return}
    $started=$Game.StartTime.ToUniversalTime()
    foreach($file in Get-ChildItem -LiteralPath $errors -File -Filter '*.txt'){
        if($file.LastWriteTimeUtc -lt $started){continue}
        $header=Get-Content -LiteralPath $file.FullName -TotalCount 20
        if($header -match '^World of WarCraft\b' -and $header -match '^ERROR #\d+\b'){
            throw "WoW reported a critical error since startup ($($file.Name)). Reopen WoW and enter the world before starting BuddyLab."
        }
    }
}
function Read-FieldState {
    if(!(Test-Path -LiteralPath $stateFile)){return}
    $share=[IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    $stream=[IO.File]::Open($stateFile,'Open','Read',$share)
    try {
        $reader=[IO.StreamReader]::new($stream)
        try { $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}
function Test-FieldShelter($State) {
    $frame=$State.frame
    if(!$frame -or $frame.Dead -or $frame.Combat -or $frame.Blocked -or $frame.Hp -lt 90 -or
       $frame.Moving -or $frame.Casting -or ($frame.Returning -and !$State.parked) -or
       ([DateTimeOffset]::UtcNow-[DateTimeOffset]$State.utc).TotalSeconds -ge 4){return $false}
    foreach($unit in $frame.Units) {
        if($unit.Dead){continue}
        if($unit.Attacker){return $false}
        if(!$unit.Hostile){continue}
        $dx=$unit.Pos.X-$frame.Pos.X
        $dy=$unit.Pos.Y-$frame.Pos.Y
        $margin=[Math]::Max(48.0,[Math]::Min(52.0,[double]$unit.Aggro+22))
        if($dx*$dx+$dy*$dy -lt $margin*$margin){return $false}
    }
    return $true
}
function Get-FieldWaitReason($Frame) {
    if($Frame.Blocked -ne $false){return 'Закрой меню, всплывающие окна и строку чата, дождись окончания ролика в WoW.'}
    if($Frame.Ui.Pane -eq 'Gossip'){return 'Закрой разговор с персонажем в WoW (Esc).'}
    if($Frame.Ui.Pane -ne 'None'){return "Закрой игровое окно диалога ($($Frame.Ui.Pane))."}
    if($Frame.Moving -or $Frame.Casting){return 'Дождись полной остановки и окончания применения способности.'}
}
function Assert-FieldSafeStart($Frame) {
    if($Frame.Dead){throw 'The observed character is dead'}
    if($Frame.Combat -or @($Frame.Units | Where-Object { $_.Attacker -and !$_.Dead }).Count){
        throw 'Персонаж в бою. Повтори запуск в безопасном месте.'
    }
    if($Frame.Hp -lt 80){throw 'Дождись восстановления как минимум 80% здоровья.'}
}
function Send-FieldRequest($State,[string]$Operation,[int]$Duration) {
    $expires=[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+10
    $tmp=Join-Path $data "ticket-$PID.tmp"
    Set-Content -LiteralPath $tmp -Value "$($State.session) $($State.pid) $expires $Operation $Duration" -Encoding ascii
    $target=Join-Path $data 'request.txt'
    if($Operation -in 'f31','field-external','close','shelter','close-camp'){
        if($Operation -eq 'field-external' -and $State.endpoint -ne 'external'){throw 'External observer required'}
        if($Operation -eq 'f31' -and $State.endpoint -ne 'lab'){throw 'Lab observer required'}
        [IO.File]::Move($tmp,$target)
    } else {Move-Item -LiteralPath $tmp -Destination $target -Force}
}
$cancelFile=Join-Path $data 'play-cancel.txt'
if($Mode -eq 'Stop'){
    [IO.File]::WriteAllText($cancelFile,[guid]::NewGuid().ToString('N'))
}
if($Mode -eq 'Play'){
    if($LabClient -eq $ExternalClient){throw 'Choose exactly one client with -LabClient or -ExternalClient'}
    $gate=[IO.File]::Open((Join-Path $data 'restart.lock'),'OpenOrCreate','ReadWrite','None')
    try {
        $releaseId=& "$PSScriptRoot/FieldRelease.ps1" -SourceOnly
        Write-Host "BuddyLab · $releaseId · сборка проверена" -ForegroundColor Cyan
        $cancel=if(Test-Path -LiteralPath $cancelFile){[IO.File]::ReadAllText($cancelFile)}
        function Assert-PlayRequested {
            $now=if(Test-Path -LiteralPath $cancelFile){[IO.File]::ReadAllText($cancelFile)}
            if($cancel -ne $now){throw 'Manual Stop cancelled startup'}
        }
        $expected=if($LabClient){'lab'}else{'external'}
        $relative=if($LabClient){'clients/wow335a/Wow.exe'}else{'../../Wow.exe'}
        $client=(Resolve-Path -LiteralPath (Join-Path $lab $relative)).Path
        $games=@(Get-Process -Name Wow -ErrorAction SilentlyContinue|Where-Object Path -EQ $client)
        if($games.Count -ne 1){throw "Enter the world in exactly one client at $client"}
        $game=$games[0]
        Assert-FieldClientReady $game
        if($PreviousSession){
            $prior=Read-FieldState
            $last=(Get-Content -LiteralPath "$data/last-request.txt" -Raw).Trim().Split(' ')
            if($prior.session -cne $PreviousSession -or $prior.pid -ne $game.Id -or $prior.endpoint -ne $expected -or
               $prior.log -notmatch '^field-[0-9]{8}-[0-9]{6}\.jsonl$' -or $prior.mode -ne 'f31' -or
               $last[0] -cne $PreviousSession -or $last[1] -ne $game.Id -or $last[3] -notin 'close','close-camp' -or
               [IO.File]::ReadAllText("$data/$($prior.log).ended") -cne $PreviousSession -or
               ($cancel -and (Get-Item $cancelFile).LastWriteTimeUtc -ge ([DateTimeOffset]$prior.utc).UtcDateTime)){
                throw 'Missing matching planned shutdown or manual Stop'
            }
            $old=Get-Content -LiteralPath "$data/decisions-$PreviousSession.jsonl" -TotalCount 1|ConvertFrom-Json
            if($old.run -cne $PreviousSession -or $old.hero_id -notmatch '^[0-9a-f]{64}$'){throw 'Missing former character identity'}
        }
        foreach($asset in @($adapter,$player,$dotnet,"$lab/scenarios/strategy.json","$lab/datasets/world-index/local-services.json","$lab/datasets/world-index/local-flights.json","$lab/datasets/world-index/map-1.json")){
            if(!(Test-Path -LiteralPath $asset -PathType Leaf)){throw "Missing component $asset"}
        }
        $strategy=Get-Content -LiteralPath "$lab/scenarios/strategy.json" -Raw|ConvertFrom-Json
        if($strategy.Tag -cnotmatch '^[a-z0-9][a-z0-9_-]{0,63}$' -or
           (Get-FileHash -LiteralPath "$lab/builds/tactics/$($strategy.Tag)/training.json").Hash -ne $strategy.TrainingSha256){
            throw 'Advisor training archive mismatch'
        }
        $available=@(Get-Process -Name CopilotBuddy -ErrorAction SilentlyContinue)
        $options=@{BuddyHome=$BuddyHome;LabClient=$LabClient}
        $active=Join-Path $work 'Bots/BuddyLab.Adapter.dll'
        if($available.Count -gt 1){throw 'Multiple CopilotBuddy processes. No switch made.'}
        $upgradeHero=$null
        do {
            if(!$available.Count){
                Assert-PlayRequested
                Assert-FieldClientReady $game
                & $PSCommandPath Stage @options
                Assert-PlayRequested
                & $PSCommandPath Observe @options
            }
            $owner=Get-Content -LiteralPath $ownerFile -Raw|ConvertFrom-Json
            $process=Get-Process -Id $owner.hostPid -ErrorAction Stop
            # Windows may hide Path for an elevated host. Both the launch record and
            # the fresh observer below must independently report the expected path.
            if(($available.Count -and $available[0].Id -ne $owner.hostPid) -or
               $owner.hostPath -ne $hostExe -or $process.ProcessName -ne 'CopilotBuddy' -or
               ($process.Path -and $process.Path -ne $hostExe) -or
               $process.StartTime.ToUniversalTime().Ticks -ne $owner.hostStarted -or
               $owner.pid -ne $game.Id){throw 'Another host or client is active. No switch made.'}
            $limit=[DateTimeOffset]::UtcNow.AddSeconds(28)
            $waitingSession=$null
            $playHero=$null
            $waitReason=$null
            do {
                Assert-PlayRequested
                $snapshot=Read-FieldState
                if($snapshot -and $snapshot.hostPid -eq $owner.hostPid -and $snapshot.hostStarted -eq $owner.hostStarted -and
                   $snapshot.hostPath -eq $hostExe -and $snapshot.pid -eq $game.Id -and
                   ([DateTimeOffset]$snapshot.utc -le [DateTimeOffset]::UtcNow) -and
                   ([DateTimeOffset]::UtcNow-[DateTimeOffset]$snapshot.utc).TotalSeconds -lt 3){
                    if($snapshot.endpoint -ne $expected){throw 'Wrong observer environment'}
                    if($snapshot.mode -ne 'observe'){throw 'Controller already running. No restart requested.'}
                    if(!$snapshot.session -or !$snapshot.heroId -or !$snapshot.frame){throw 'Missing observer identity or frame'}
                    if($waitingSession -and ($snapshot.session -cne $waitingSession -or $snapshot.heroId -cne $playHero)){
                        throw 'Observer or character changed during startup'
                    }
                    $playHero=$snapshot.heroId
                    Assert-FieldSafeStart $snapshot.frame
                    $hint=Get-FieldWaitReason $snapshot.frame
                    if(!$hint){break}
                    $waitingSession=$snapshot.session
                    if($waitReason -ne $hint){
                        $waitReason=$hint
                        Write-Host "BuddyLab ждёт готовности. $waitReason" -ForegroundColor Yellow
                    }
                }
                if($process.HasExited -or [DateTimeOffset]::UtcNow -ge $limit){
                    Assert-FieldClientReady $game
                    if($waitReason){throw "Управление не включено. $waitReason Повтори запуск."}
                    throw 'No fresh observer. Check the selected druid and host window.'
                }
                Start-Sleep -Milliseconds 350
            } while($true)
            if($upgradeHero -and $snapshot.heroId -cne $upgradeHero){throw 'Character changed during observer upgrade'}
            if((Get-FileHash -LiteralPath $active).Hash -eq (Get-FileHash -LiteralPath $adapter).Hash){
                $null=& "$PSScriptRoot/FieldRelease.ps1" -Snapshot $snapshot -Observer
                break
            }
            # Only an explicit Play may replace the same idle observer. A running
            # controller never reaches this point. No forced close or retry.
            if(!$available.Count -or $upgradeHero -or !(Test-FieldShelter $snapshot) -or
               (Test-Path -LiteralPath "$data/request.txt")){
                throw 'Не удалось безопасно заменить наблюдатель. Остановись вдали от противников.'
            }
            Assert-PlayRequested
            $upgradeHero=$snapshot.heroId
            Write-Host 'Обновляю неактивный наблюдатель BuddyLab. WoW останется открыт.'
            Send-FieldRequest $snapshot close 1
            if(!$process.WaitForExit(9000)){throw 'Наблюдатель не закрылся. Повторный запуск отменён.'}
            $available=@()
        } while($true)
        $playSession=$snapshot.session
        $Mode='F31'
        $continuous=$true
    } catch {$gate.Dispose();throw}
}
try {
function Stop-FieldHost {
    $running=@(Get-Process -Name CopilotBuddy -ErrorAction SilentlyContinue)
    if(!$running.Count){Write-Output 'BuddyLab host already closed';return}
    if(!(Test-Path -LiteralPath $ownerFile)){throw 'No matching BuddyLab launch record'}
    $owned=Get-Content -LiteralPath $ownerFile -Raw|ConvertFrom-Json
    $process=$running|Where-Object Id -EQ $owned.hostPid|Select-Object -First 1
    if(!$process -or $owned.hostPath -ne $hostExe -or $process.StartTime.ToUniversalTime().Ticks -ne $owned.hostStarted){
        throw 'The running host does not match this launch record'
    }
    $state=Read-FieldState
    $sameHost=$state -and $state.hostPid -eq $owned.hostPid -and $state.hostStarted -eq $owned.hostStarted -and
        $state.hostPath -eq $hostExe -and $state.pid -eq $owned.pid
    # The bridge publishes the final frame with the former mode immediately
    # before TreeRoot.Stop. The stopped adapter cannot consume a close ticket.
    $terminalDeath=$sameHost -and $state.mode -eq 'f31' -and $state.effect -eq 'dead' -and
        $state.frame.Dead -and $state.frame.Hp -eq 0
    # Manual Stop can leave the last active frame on disk. A receipt must
    # match this exact run, never another session sharing the same trace.
    $ended=$false
    if($sameHost -and $state.mode -eq 'f31' -and $state.log -match '^field-[0-9]{8}-[0-9]{6}\.jsonl$' -and
        $state.session -match '^[0-9a-f]{32}$'){
        $receipt=Join-Path $data ($state.log+'.ended')
        $ended=(Test-Path -LiteralPath $receipt) -and [IO.File]::ReadAllText($receipt) -ceq $state.session
    }
    if($sameHost -and !$terminalDeath -and !$ended -and
        ([DateTimeOffset]::UtcNow-[DateTimeOffset]$state.utc).TotalSeconds -lt 5){
        if(!(Test-FieldShelter $state) -or $state.mode -in 'camp','level','auto','home','village'){
            if($state.mode -notin 'camp','level','auto','home','village','guard'){throw 'Unsafe to close. No active controller to move to shelter.'}
            Send-FieldRequest $state guard 180
            $deadline=[DateTimeOffset]::UtcNow.AddSeconds(120)
            do {
                Start-Sleep -Milliseconds 550
                $now=Read-FieldState
                if(!$now -or $now.session -ne $state.session){throw 'Session changed during return'}
                if($now.mode -eq 'guard' -and $now.frame.Guarding -and (Test-FieldShelter $now)){break}
            } while([DateTimeOffset]::UtcNow -lt $deadline)
            if($now.mode -ne 'guard' -or !(Test-FieldShelter $now)){throw 'Shelter not confirmed. Controller remains active.'}
        }
        Send-FieldRequest $state close 1
        $null=$process.WaitForExit(9000)
        if(!$process.HasExited -and !(Test-FieldShelter (Read-FieldState))){throw 'Close declined. Safety may have changed.'}
    } elseif(!$terminalDeath -and !$ended -and $state.mode -in 'guard','auto','level','village','camp','home','f31'){
        throw 'Active session has no fresh safety confirmation'
    }
    if(!$process.HasExited){
        $script=Join-Path $PSScriptRoot 'Close-FieldWindow.ps1'
        $argsText="-NoProfile -NonInteractive -File ""$script"" -HostNumber $($process.Id) -StartTicks $($owned.hostStarted) -GameNumber $($owned.pid)"
        $shell=Join-Path $env:ProgramFiles 'PowerShell\7\pwsh.exe'
        $helper=Start-Process -FilePath $shell -Verb RunAs -WindowStyle Hidden -ArgumentList $argsText -Wait -PassThru
        if($helper.ExitCode -ne 0){throw "Graceful close failed (code $($helper.ExitCode)). No forced termination."}
    }
    if(!$process.WaitForExit(2500)){throw 'Previous host is still running'}
    Write-Output "Closed BuddyLab host $($process.Id)"
}
if($Mode -eq 'Close' -and $WaitForCamp){
    # A walking F3.1 worker may resume en route while the launcher is
    # reading the snapshot. Let the bridge recheck each close in its pulse.
    $initial=Read-FieldState
    $owner=Get-Content -LiteralPath $ownerFile -Raw|ConvertFrom-Json
    $hostProcess=Get-Process -Id $owner.hostPid -ErrorAction Stop
    if($owner.hostPath -ne $hostExe -or $hostProcess.ProcessName -ne 'CopilotBuddy' -or
        $hostProcess.StartTime.ToUniversalTime().Ticks -ne $owner.hostStarted -or
        $initial.mode -ne 'f31' -or $initial.hostPid -ne $owner.hostPid -or
        $initial.hostStarted -ne $owner.hostStarted -or $initial.pid -ne $owner.pid -or
        $initial.hostPath -ne $hostExe){throw 'No matching active field session'}
    $deadline=[DateTimeOffset]::UtcNow.AddMinutes(15)
    $cancel=if(Test-Path $cancelFile){[IO.File]::ReadAllText($cancelFile)}
    $attempts=0
    $renew=[DateTimeOffset]::MinValue
    while([DateTimeOffset]::UtcNow -lt $deadline -and $attempts -lt 8){
        Start-Sleep -Milliseconds 175
        $row=Read-FieldState
        $now=if(Test-Path $cancelFile){[IO.File]::ReadAllText($cancelFile)}
        if(!$row -or $row.session -ne $initial.session -or $row.mode -ne 'f31' -or $row.frame.Dead -or
            $row.hostPid -ne $owner.hostPid -or $row.pid -ne $owner.pid -or $hostProcess.HasExited -or
            $now -ne $cancel){throw 'Update cancelled. Session ended or changed.'}
        if($initial.heroId){
            if($row.heroId -cne $initial.heroId){throw 'Character changed'}
            if(([DateTimeOffset]::UtcNow-[DateTimeOffset]$row.utc).TotalSeconds -gt 1){continue}
            if([DateTimeOffset]::UtcNow -ge $renew){
                Send-FieldRequest $row shelter 180
                $renew=[DateTimeOffset]::UtcNow.AddSeconds(120)
                continue
            }
            if(!$row.parked){continue}
        }
        if(!(Test-FieldShelter $row) -or $row.frame.Ui.Pane -ne 'None' -or $row.frame.Camp.Shops.Count -lt 2 -or
            $row.frame.Travel.Taxi.Flying -or $row.frame.Bag.Drinking -or $row.frame.Bag.Eating -or
            $row.answer.Action.Op -notin 'Wait','Halt' -or
            ([DateTimeOffset]::UtcNow-[DateTimeOffset]$row.utc).TotalSeconds -gt 1){continue}
        if(Test-Path (Join-Path $data 'request.txt')){throw 'Another command is pending'}
        $closeAction=if($initial.heroId){'close-camp'}else{'close'}
        Send-FieldRequest $row $closeAction 1
        $attempts++
        if($hostProcess.WaitForExit(11000)){
            Write-Output "Closed at camp, seq=$($row.frame.Seq) HP=$($row.frame.Hp) services=$($row.frame.Camp.Shops.Count)"
            return
        }
    }
    throw 'No confirmed safe stop at camp. No restart attempted.'
}
if($Mode -eq 'Close'){Stop-FieldHost;return}
if($Mode -eq 'Restart'){
    $old=Read-FieldState
    $options=@{BuddyHome=$BuddyHome;LabClient=$LabClient}
    if(!(Test-Path $adapter) -or !(Test-Path $player)){throw 'Build both components before restarting'}
    $gate=[IO.File]::Open((Join-Path $data 'restart.lock'),'OpenOrCreate','ReadWrite','None')
    try {
        Stop-FieldHost
        & $PSCommandPath Stage @options
        & $PSCommandPath Observe @options
        $owner=Get-Content -LiteralPath $ownerFile -Raw|ConvertFrom-Json
        $limit=[DateTimeOffset]::UtcNow.AddSeconds(25)
        do {
            Start-Sleep -Milliseconds 350
            $now=Read-FieldState
            if($now -and $now.session -ne $old.session -and $now.mode -eq 'observe' -and
               $now.hostPid -eq $owner.hostPid -and $now.hostStarted -eq $owner.hostStarted -and
               $now.pid -eq $owner.pid -and $now.hostPath -eq $hostExe -and
               ([DateTimeOffset]::UtcNow-[DateTimeOffset]$now.utc).TotalSeconds -lt 3){
                # Recover only our interrupted merchant visit. Never repeat the transaction.
                if($old.pid -eq $now.pid -and $old.mode -in 'auto','level','camp','village' -and
                   $old.effect -eq 'Sell' -and $old.frame.Ui.Pane -eq 'Merchant' -and
                   $now.frame.Ui.Pane -eq 'Merchant' -and
                   ([DateTimeOffset]::UtcNow-[DateTimeOffset]$old.utc).TotalSeconds -lt 600){
                    $vendor=$old.answer.Action.Id
                    if($vendor -and @($now.frame.Camp.Shops | Where-Object {$_.Vendor -and $_.Reach -and $_.Id -eq $vendor}).Count -eq 1){
                        Send-FieldRequest $now "dismiss-$vendor" 1
                        Write-Output 'Requested closure of the interrupted sale window'
                    }
                }
                if($old.mode -in 'guard','camp','village','home','auto','level' -and $now.pid -eq $old.pid -and
                    $now.frame.Ui.Pane -eq 'None' -and (Test-FieldShelter $now)){
                    Send-FieldRequest $now guard 180
                    Write-Output "Requested guard after restart of $($now.hostPid) for WoW $($now.pid)"
                } else {
                    Write-Output "Fresh observer $($now.hostPid) for WoW $($now.pid), session $($now.log)"
                }
                return
            }
        } while([DateTimeOffset]::UtcNow -lt $limit)
        throw 'The new host has not confirmed a fresh observation. No gameplay was requested.'
    } finally {$gate.Dispose()}
}
if($Mode -eq 'Recheck'){
    if(!$Report){throw 'Supply -Report pointing to a prior expedition summary.json'}
    & $dotnet $player recheck $Report
    if($LASTEXITCODE){throw 'Some prior failures are still present. See the new report.'}
    return
}
if($Mode -eq 'Lifts'){
    if(!$TransportFile){$TransportFile=Join-Path $data 'TransportAnimation.dbc'}
    if(!(Test-Path -LiteralPath $TransportFile -PathType Leaf)){throw 'Supply -TransportFile pointing to the local TransportAnimation.dbc'}
    & $dotnet $player lifts $TransportFile
    if($LASTEXITCODE){throw 'Lift simulation failed'}
    return
}
if($Mode -eq 'Expedition'){
    if(!$PSBoundParameters.ContainsKey('Seconds')){$Seconds=1800}
    & $dotnet $player expedition --scenario $Scenario --runs $Runs --seed $Seed --rate $Rate --seconds $Seconds --workers $Workers --hz $Hz
    if($LASTEXITCODE){throw 'Some examples did not reach their verified outcome. See the expedition report.'}
    return
}
if($Mode -eq 'Index'){
    & $dotnet $player index
    if($LASTEXITCODE){throw 'World index build failed'}
    return
}
if ($Mode -eq 'Build') {
    # The post-session reviewer must read the same command enum as the running player.
    & $dotnet build (Join-Path $PSScriptRoot DecisionTests) -c Release -p:NuGetAudit=false -v:q
    if($LASTEXITCODE){ throw 'Player and reviewer build failed' }
    & (Join-Path $lab 'tools\dotnet-win-x86\dotnet.exe') build (Join-Path $PSScriptRoot Bridge) -c Release "-p:BuddyHome=$BuddyHome" -p:NuGetAudit=false -v:q
    if($LASTEXITCODE){ throw 'Client module build failed' }
    & $PSCommandPath Index
    return
}
if($Mode -eq 'Review'){ & node (Join-Path $PSScriptRoot 'FieldReview.mjs');return }
if($Mode -eq 'Learn' -and (Get-Process -Name CopilotBuddy -ErrorAction SilentlyContinue)){
    throw 'Rebuild combat experience between sessions only'
}
if ($Mode -in 'Practice','Replay','Ravine','Learn'){
    & $dotnet $player $Mode.ToLowerInvariant()
    if($LASTEXITCODE){throw "$Mode failed"}
    return
}
if ($Mode -in 'Stage','Open','Observe'){
    if(Get-Process -Name CopilotBuddy -ErrorAction SilentlyContinue){throw 'Another CopilotBuddy is running'}
    if($Mode -eq 'Stage'){
        $null=& "$PSScriptRoot/FieldRelease.ps1" -SourceOnly
        & (Join-Path $PSScriptRoot 'Install-FieldUpdate.ps1')
        foreach($folder in 'Bots','Settings','Logs','Plugins','Routines','temp','local','roaming'){
            New-Item -Path (Join-Path $work $folder) -ItemType Directory -Force | Out-Null
        }
        $files=Get-ChildItem -LiteralPath $BuddyHome -File | Where-Object Extension -In '.dll','.bin','.exe','.config','.json','.db'
        foreach($file in $files){
            $dest=Join-Path $work $file.Name
            if(!(Test-Path -LiteralPath $dest) -or (Get-FileHash -LiteralPath $dest).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash){
                Copy-Item -LiteralPath $file.FullName -Destination $dest -Force
            }
        }
        if(!(Test-Path -LiteralPath (Join-Path $work 'Data'))){
            Copy-Item -LiteralPath (Join-Path $BuddyHome 'Data') -Destination $work -Recurse -Force
        }
        $confirmed=(Get-ChildItem -LiteralPath (Join-Path $work 'Logs') -File -Filter '*.log' |
            Select-String -SimpleMatch 'New bot added: BuddyLab Field' | Select-Object -First 1)
        $dll=Get-Item -LiteralPath $adapter
        $label=[Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes($dll.FullName))
        $label2=[Text.Encoding]::Unicode.GetString([IO.File]::ReadAllBytes($dll.FullName),1,($dll.Length-1))
        if($confirmed -and ($label.Contains('BuddyLab Field') -or $label2.Contains('BuddyLab Field')) -and
            [Reflection.AssemblyName]::GetAssemblyName($dll.FullName).Name -eq 'BuddyLab.Adapter'){
            Set-Content -LiteralPath (Join-Path $work 'loaded.sha256') -Value (Get-FileHash -LiteralPath $adapter).Hash -Encoding ascii
        }
        Copy-Item -LiteralPath $adapter -Destination (Join-Path $work 'Bots') -Force
        Set-Content -LiteralPath (Join-Path $work terrain.txt) -Value $env:BUDDYLAB_MAPS -Encoding utf8
        $stagedId=& "$PSScriptRoot/FieldRelease.ps1"
        Write-Output "Staged $work ($stagedId)"
        return
    }
    $exePath=if($LabClient){'clients\wow335a\Wow.exe'}else{'..\..\Wow.exe'}
    $client=(Resolve-Path -LiteralPath (Join-Path $lab $exePath)).Path
    $wow=@(Get-Process -Name Wow -ErrorAction Stop | Where-Object Path -EQ $client)
    if($wow.Count -ne 1){throw 'Expected one matching game client'}
    Assert-FieldClientReady $wow[0]
    $active=Join-Path $work 'Bots\BuddyLab.Adapter.dll'
    if((Get-FileHash -LiteralPath $active).Hash -ne (Get-FileHash -LiteralPath $adapter).Hash){throw 'Please stage the current module'}
    if(@(Get-ChildItem -LiteralPath (Join-Path $work 'Bots') -Recurse -File).Count -ne 1){throw 'Unexpected extra modules'}
    if(Get-ChildItem -LiteralPath (Join-Path $work 'Plugins') -Recurse -File){throw 'Unexpected plugins'}
    $env:DOTNET_ROOT_X86=Join-Path $BuddyHome 'dotnet-x86'
    $env:LOCALAPPDATA=Join-Path $work 'local'
    $env:APPDATA=Join-Path $work 'roaming'
    $env:TMP=$env:TEMP=Join-Path $work 'temp'
    $arguments="/pid=$($wow[0].Id)"
    if($Mode -eq 'Observe'){
        $signature=Join-Path $work 'loaded.sha256'
        if(!(Test-Path -LiteralPath $signature) -or (Get-Content -LiteralPath $signature -First 1) -ne (Get-FileHash -LiteralPath $active).Hash) {
            throw 'Open and verify the new module in the bot selector first.'
        }
        $arguments+=' /botname="BuddyLab Field"'
    }
    $started=Start-Process -FilePath $hostExe -WorkingDirectory $work -ArgumentList $arguments -Verb RunAs -WindowStyle Normal -PassThru
    $live=Get-Process -Id $started.Id
    $stamp=[ordered]@{hostPid=$live.Id;hostStarted=$live.StartTime.ToUniversalTime().Ticks;hostPath=$hostExe;pid=$wow[0].Id}
    $stamp | ConvertTo-Json -Compress | Set-Content -LiteralPath "$ownerFile.tmp" -Encoding utf8
    Move-Item -LiteralPath "$ownerFile.tmp" -Destination $ownerFile -Force
    $live|Select-Object Id,ProcessName
    return
}
if($Mode -eq 'F31' -and !$ExternalClient){
    if(!$LabClient){throw 'F3.1 requires -LabClient'}
    . "$lab/server/native-lab.ps1"
    & "$lab/server/start-local-client.ps1" -CheckOnly
    $game=Get-Process -Name Wow -ErrorAction Stop
    if(@($game).Count -ne 1 -or $game.Path -ne (Join-Path $lab 'clients/wow335a/Wow.exe') -or !$game.Responding){
        throw 'One responsive local game required'
    }
    $hero=wsl.exe --distribution $LabDistro --user root --cd "$LabLinux/server" --exec python3 -B f31_hero.py --check Taurleaf
    if($LASTEXITCODE){throw 'Local owner not verified'}
    $hero=$hero|ConvertFrom-Json
    if(!$hero.online -or $hero.owner -cnotmatch '^[A-F0-9]{64}$'){throw 'Invalid local owner'}
    if(!$PSBoundParameters.ContainsKey('Seconds')){$continuous=$true}
}
if($Mode -eq 'F31' -and $ExternalClient -and !$playSession){throw 'Use Play -ExternalClient'}
$row=Read-FieldState
if(!$row -and $Mode -eq 'Stop'){Write-Output 'Startup cancelled. No observer registered.';return}
if(!$row){throw 'No BuddyLab observation is available'}
$age=([DateTimeOffset]::UtcNow-[DateTimeOffset]$row.utc).TotalSeconds
if($Mode -eq 'Status'){
    # The last trace record may be newer than the throttled current.json.
    if($age -ge 5 -and $row.log -match '^field-\d{8}-\d{6}\.jsonl$'){
        $traceFile=Join-Path $data $row.log
        if(Test-Path -LiteralPath $traceFile){
            try {
                $tail=Get-Content -LiteralPath $traceFile -Tail 1 | ConvertFrom-Json -ErrorAction Stop
                if($tail.session -eq $row.session -and $tail.pid -eq $row.pid -and $tail.frame.Seq -ge $row.frame.Seq -and $tail.frame.Dead){
                    $row=$tail
                    $age=([DateTimeOffset]::UtcNow-[DateTimeOffset]$row.utc).TotalSeconds
                }
            } catch { Write-Verbose 'Incomplete terminal log record' }
        }
    }
    $f=$row.frame
    [pscustomobject]@{endpoint=$row.endpoint;advice=$row.answer.Advice;agenda=$row.answer.Agenda;mode=if($f.Dead){'dead'}elseif($age -ge 5){'offline'}elseif($row.mode -eq 'f31' -and ($row.cameraHold -or !$row.startedSeq)){'recovering'}else{$row.mode};capture=$row.answer.Capture;dead=[bool]$f.Dead;reason=$row.lastReason;hostPid=$row.hostPid;age=[math]::Round($age,1);log=$row.log;level=$f.Level;zone=$f.Zone;chief=$f.Chief;heads=$f.Heads;
        pos=$f.Pos;book=$row.book;hunt=$f.Hunt;delivery=$f.Delivery;rite=$f.Rite;belts=$f.Belts;hp=$f.Hp;
        mana=$f.Mana;water=$f.Bag.Water;coins=$f.Camp.Coins;guarding=(!$f.Dead -and $f.Guarding);safe=(Test-FieldShelter $row);slots=$f.Slots;combat=$f.Combat;units=$f.Units.Count;effect=$row.effect;action=$row.answer.Action} | ConvertTo-Json -Depth 5
    return
}
if($row.frame.Dead -and $Mode -ne 'Stop'){throw 'The observed character is dead'}
$switching=($Mode -in 'Guard','Home' -and $row.mode -in 'auto','level','village','camp','guard','home') -or
    ($row.mode -eq 'guard' -and $Mode -in 'Auto','Level','Camp','Village')
if($Mode -ne 'Stop' -and ($age -gt 4 -or $age -lt 0 -or (!$switching -and $row.mode -ne 'observe'))){throw 'A fresh idle observer is required'}
if($Mode -eq 'Scout' -and $Seconds -gt 25){throw 'Scout is limited to 25 seconds'}
if($Mode -eq 'F31'){
    if($PreviousSession -and (!$playSession -or $game.HasExited -or $row.heroId -cne $old.hero_id -or
       $age -gt 1.5 -or !(Test-FieldShelter $row) -or $row.frame.Camp.Shops.Count -lt 2 -or
       $row.frame.Travel.Taxi.Flying -or $row.frame.Travel.Swimming -or $row.frame.Bag.Drinking -or $row.frame.Bag.Eating)){
        throw 'Restart requires the same character in a safe camp'
    }
    if($playSession -and ($row.session -cne $playSession -or $row.heroId -cne $playHero)){
        throw 'Observer or character changed during startup'
    }
    if($ExternalClient){
        if($row.endpoint -ne 'external'){throw 'Wrong observer endpoint'}
    }
    $hostState=Get-Content -Raw -LiteralPath $ownerFile|ConvertFrom-Json
    if($row.pid -ne $game.Id -or $row.hostPid -ne $hostState.hostPid -or $row.hostStarted -ne $hostState.hostStarted){
        throw 'Game or observer process changed during startup'
    }
    if(!$ExternalClient -and ($row.frame.Level -ne $hero.level -or $row.frame.Map -ne $hero.map -or $row.frame.Zone -ne $hero.zone)){
        throw 'Local character level or location changed during startup'
    }
    Assert-FieldSafeStart $row.frame
    $hint=Get-FieldWaitReason $row.frame
    if($hint){throw "Управление не включено. $hint"}
    if(Test-Path -LiteralPath "$data/request.txt"){throw 'Предыдущая команда BuddyLab ещё не обработана.'}
    if(!$ExternalClient){
        $permit=@{pid=$game.Id;character=$hero.character;owner=$hero.owner;level=$hero.level;map=$hero.map;zone=$hero.zone;
            expires=[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+60}
        $permit|ConvertTo-Json -Compress|Set-Content -LiteralPath "$data/f31-$PID.tmp" -Encoding utf8NoBOM
        Move-Item -LiteralPath "$data/f31-$PID.tmp" -Destination "$data/f31-permit.json" -Force
    }
}
$duration=if($Mode -eq 'F31' -and $continuous){0}else{$Seconds}
if($playSession){Assert-PlayRequested}
$operation=if($Mode -eq 'F31' -and $ExternalClient){'field-external'}else{$Mode.ToLowerInvariant()}
Send-FieldRequest $row $operation $duration
if($Mode -eq 'F31'){
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(12)
    do {
        Start-Sleep -Milliseconds 250
        if($playSession){Assert-PlayRequested}
        $live=Read-FieldState
        if(!$live -or $live.frame.Seq -le $row.frame.Seq){continue}
        if($live.hostPid -ne $row.hostPid -or $live.session -ne $row.session -or $live.pid -ne $row.pid){
            throw "F3.1 session ended or changed. $($live.lastReason)"
        }
        if($live.mode -eq 'f31' -and $live.startedSeq -gt $row.frame.Seq -and $live.startedSeq -le $live.frame.Seq -and
           !$live.cameraHold -and $live.answer.Advice -and $live.endpoint -eq $row.endpoint -and
           ([DateTimeOffset]::UtcNow-[DateTimeOffset]$live.utc).TotalSeconds -lt 3){
            $background=if($live.answer.Capture.State -eq 'minimized'){' WoW свёрнут, работают данные клиента.'}
                elseif($live.answer.Capture.State -eq 'telemetry'){' Данные клиента подтверждены, захват изображения восстанавливается.'}
                else{''}
            $runningId=& "$PSScriptRoot/FieldRelease.ps1" -Snapshot $live -ExpectedSession $row.session
            Write-Output "BuddyLab active ($($live.endpoint)) · $runningId · оба модуля подтверждены.$background E3 $($live.answer.Advice.Tactics), E4 $($live.answer.Advice.PaceSamples). $($live.answer.Action.Reason)"
            return
        }
    } while([DateTimeOffset]::UtcNow -lt $deadline)
    if($live.session -eq $row.session -and $live.pid -eq $row.pid -and $live.hostPid -eq $row.hostPid){
        # The launcher timeout is not a manual Stop. Only the same continuous
        # controller can wait for recovery. Never queue a second start.
        if($continuous -and $live.mode -eq 'f31' -and $live.endpoint -eq $row.endpoint -and
            $live.heroId -ceq $row.heroId -and $live.hostStarted -eq $row.hostStarted -and
            !$live.frame.Dead -and !$process.HasExited -and !$game.HasExited -and
            !((Test-Path "$data/$($live.log).ended") -and [IO.File]::ReadAllText("$data/$($live.log).ended") -ceq $live.session)){
            Write-Warning "BuddyLab ждёт восстановления. Управление пока не подтверждено. $($live.answer.Action.Reason) $($live.answer.Capture.Error)"
            return
        }
        Send-FieldRequest $row stop 1
    }
    throw "No confirmed F3.1 action. $($live.lastReason)"
}
elseif($Mode -eq 'Stop'){
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(4)
    do {
        Start-Sleep -Milliseconds 150
        $after=Read-FieldState
        if($after.pid -eq $row.pid -and $after.hostPid -eq $row.hostPid -and $after.mode -eq 'observe' -and
           $after.lastReason -eq 'stop requested' -and $after.frame.Seq -gt $row.frame.Seq){
            Write-Output 'Stop confirmed. No automatic restart.'
            return
        }
    } while([DateTimeOffset]::UtcNow -lt $deadline)
    throw 'Stop requested but not confirmed. Check the Stop button in CopilotBuddy.'
}
elseif($Mode -eq 'Auto'){Write-Output "Requested continuous autonomy on session $($row.pid)"}
elseif($Mode -eq 'Guard'){Write-Output "Requested defensive standby on session $($row.pid)"}
else{Write-Output "Requested $Mode for $Seconds s on session $($row.pid)"}
} finally {if($playSession -and $gate){$gate.Dispose()}}

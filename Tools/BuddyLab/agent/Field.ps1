[CmdletBinding()]
param(
    [Parameter(Position=0)]
    [ValidateSet('Build','Index','Stage','Open','Observe','Close','Restart','Status','Preview','Scout','Hunt','Pair','Rite','Camp','Village','Home','Guard','Level','Auto','Stop','Practice','Replay','Ravine','Review','Learn','Expedition','Lifts','Recheck')]
    [string]$Mode='Status',
    [ValidateRange(1,3600)][int]$Seconds=20,
    [string]$BuddyHome='E:\CopilotBuddy-Playerbots-External-Test',
    [switch]$LabClient,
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
if($Mode -eq 'Level' -and $Seconds -gt 900){throw 'Level cannot exceed 900 seconds'}
if($Mode -eq 'Level' -and !$PSBoundParameters.ContainsKey('Seconds')){$Seconds=600}
if($Mode -in 'Village','Home','Guard' -and !$PSBoundParameters.ContainsKey('Seconds')){$Seconds=180}
if($Mode -notin 'Level','Expedition' -and $Seconds -gt 180){throw 'Only Level and Expedition support runs above 180 seconds'}
function Read-FieldState {
    if(!(Test-Path -LiteralPath $stateFile)){return}
    $share=[IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete
    $stream=[IO.File]::Open($stateFile,'Open','Read',$share)
    try {
        $reader=[IO.StreamReader]::new($stream)
        try { $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
}
function Send-FieldRequest($State,[string]$Operation,[int]$Duration) {
    $expires=[DateTimeOffset]::UtcNow.ToUnixTimeSeconds()+10
    $tmp=Join-Path $data "ticket-$PID.tmp"
    Set-Content -LiteralPath $tmp -Value "$($State.session) $($State.pid) $expires $Operation $Duration" -Encoding ascii
    Move-Item -LiteralPath $tmp -Destination (Join-Path $data 'request.txt') -Force
}
function Test-FieldShelter($State) {
    $frame=$State.frame
    if(!$frame -or $frame.Dead -or $frame.Combat -or $frame.Blocked -or $frame.Hp -lt 90 -or
       $frame.Moving -or $frame.Casting -or $frame.Returning -or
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
    if($state -and $state.hostPid -eq $owned.hostPid -and $state.hostStarted -eq $owned.hostStarted -and
        $state.hostPath -eq $hostExe -and $state.pid -eq $owned.pid -and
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
    } elseif($state.mode -in 'guard','auto','level','village','camp','home'){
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
    & $dotnet build (Join-Path $PSScriptRoot Player) -c Release -p:NuGetAudit=false -v:q
    if($LASTEXITCODE){ throw 'Player build failed' }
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
        Write-Output "Staged $work"
        return
    }
    $exePath=if($LabClient){'clients\wow335a\Wow.exe'}else{'..\..\Wow.exe'}
    $client=(Resolve-Path -LiteralPath (Join-Path $lab $exePath)).Path
    $wow=@(Get-Process -Name Wow -ErrorAction Stop | Where-Object Path -EQ $client)
    if($wow.Count -ne 1){throw 'Expected one matching game client'}
    if(!$wow[0].Responding){throw 'Game is not responding'}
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
$row=Read-FieldState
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
    [pscustomobject]@{mode=if($f.Dead){'dead'}elseif($age -lt 5){$row.mode}else{'offline'};dead=[bool]$f.Dead;reason=$row.lastReason;hostPid=$row.hostPid;age=[math]::Round($age,1);log=$row.log;level=$f.Level;zone=$f.Zone;chief=$f.Chief;heads=$f.Heads;
        pos=$f.Pos;book=$row.book;hunt=$f.Hunt;delivery=$f.Delivery;rite=$f.Rite;belts=$f.Belts;hp=$f.Hp;
        mana=$f.Mana;water=$f.Bag.Water;coins=$f.Camp.Coins;guarding=(!$f.Dead -and $f.Guarding);safe=(Test-FieldShelter $row);slots=$f.Slots;combat=$f.Combat;units=$f.Units.Count;effect=$row.effect;action=$row.answer.Action} | ConvertTo-Json -Depth 5
    return
}
if($row.frame.Dead -and $Mode -ne 'Stop'){throw 'The observed character is dead'}
$switching=($Mode -in 'Guard','Home' -and $row.mode -in 'auto','level','village','camp','guard','home') -or
    ($row.mode -eq 'guard' -and $Mode -in 'Auto','Level','Camp','Village')
if($Mode -ne 'Stop' -and ($age -gt 4 -or $age -lt 0 -or (!$switching -and $row.mode -ne 'observe'))){throw 'A fresh idle observer is required'}
if($Mode -eq 'Scout' -and $Seconds -gt 25){throw 'Scout is limited to 25 seconds'}
Send-FieldRequest $row $Mode.ToLowerInvariant() $Seconds
if($Mode -eq 'Auto'){Write-Output "Requested continuous autonomy on session $($row.pid)"}
elseif($Mode -eq 'Guard'){Write-Output "Requested defensive standby on session $($row.pid)"}
else{Write-Output "Requested $Mode for $Seconds s on session $($row.pid)"}

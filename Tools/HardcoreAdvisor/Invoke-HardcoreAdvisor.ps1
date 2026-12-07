[CmdletBinding()]
param(
    [string]$LogDirectory = '.\Logs',
    [switch]$ObstacleReported,
    [switch]$DryRun,
    [switch]$Watch,
    [switch]$ChooseDetours,
    [ValidateRange(1, 20)]
    [int]$MaxDecisions = 3
)

$ErrorActionPreference = 'Stop'
$directory = Get-Item -LiteralPath $LogDirectory
if (-not $DryRun -and [string]::IsNullOrWhiteSpace($env:OPENAI_API_KEY)) {
    throw 'Set OPENAI_API_KEY in this PowerShell session or use -DryRun.'
}

if ($ChooseDetours -and -not $Watch) { throw '-ChooseDetours requires -Watch.' }
$detourFolder = Join-Path $directory.Parent.FullName 'Hardcore'

$choices = @(
    @{ value = 'inspect_travel_progress'; description = 'The character is travelling and appears stalled. Compare actual position changes against the intended move.' }
    @{ value = 'inspect_quest_interaction'; description = 'A quest dialog opened, but completion has not been confirmed. Inspect interaction and quest completion.' }
    @{ value = 'inspect_hardcore_guard'; description = 'A safety veto or retreat is reported. Inspect the specific guard reason and available alternatives.' }
    @{ value = 'review_cast_window'; description = 'Compare health loss, latency and cast duration. Check a shorter spell, melee or retreat if the longer cast does not fit.' }
    @{ value = 'review_consumables'; description = 'Check tagged potions and flasks for usability and cooldown. Consider their role along with the current health, mana and combat pressure.' }
    @{ value = 'visit_vendor_now'; description = 'The bags are blocking progress or a nearby vendor makes immediate grey-item sale efficient. Resume the quest after freeing slots.' }
    @{ value = 'defer_vendor_visit'; description = 'The bags have sufficient room and the merchant is a detour. Keep working on the quest and sell when a vendor is closer.' }
    @{ value = 'check_class_training'; description = 'A new even-level bracket is due for class training. Check for a reachable class trainer and available services before more leveling.' }
    @{ value = 'observe_existing_action'; description = 'Evidence shows normal progress or is too limited. Continue observation without assuming a cause.' }
)

function Read-CombatNumber($Value, [double]$Maximum) {
    if ($Value -isnot [ValueType] -or $Value -is [bool] -or -not [double]::IsFinite($Value)) { throw 'Invalid numeric combat field.' }
    return [Math]::Clamp([double]$Value, 0, $Maximum)
}

function Read-CombatSnapshot([string]$Payload) {
    if ($Payload.Length -gt 8192) { return }
    try {
        $sample = ConvertFrom-Json -InputObject $Payload -Depth 6
        if ($sample.action -cnotin @('AwaitContact','Attack','Heal','Root','Finish','Retreat','Stop')) { return }
        $result = [ordered]@{
            action = $sample.action
            level = Read-CombatNumber $sample.level 80
            hp = Read-CombatNumber $sample.hp 100
            mana = Read-CombatNumber $sample.mana 100
            hp_points = Read-CombatNumber ($sample.hpPoints ?? 0) 1000000
            max_hp_points = Read-CombatNumber ($sample.maxHpPoints ?? 0) 1000000
            mana_points = Read-CombatNumber $sample.manaPoints 100000
            health_loss_per_second = Read-CombatNumber $sample.hpLossPerSecond 200
            latency_ms = Read-CombatNumber $sample.latencyMs 30000
            cast_id = Read-CombatNumber ($sample.castId ?? 0) 1000000
            cast_remaining_ms = Read-CombatNumber $sample.castLeftMs 60000
            moving = $sample.moving -eq $true
            global_cooldown = $sample.globalCooldown -eq $true
            auras = @($sample.auras | Where-Object { $_ } | Select-Object -First 18 | ForEach-Object {
                @{ id = Read-CombatNumber $_.id 1000000; stacks = Read-CombatNumber $_.stacks 255
                   remaining_ms = Read-CombatNumber $_.remainingMs 86400000; harmful = $_.harmful -eq $true }
            })
            enemies = @($sample.enemies | Select-Object -First 6 | ForEach-Object {
                @{ id = Read-CombatNumber $_.id 1000000; hp = Read-CombatNumber $_.hp 100
                   distance = Read-CombatNumber $_.distance 500; level = Read-CombatNumber $_.level 100
                   unsafe = $_.unsafeEnemy -eq $true; rootable = $_.rootable -eq $true; in_melee = $_.melee -eq $true
                   aggressive = $_.aggressive -eq $true; hp_points = Read-CombatNumber ($_.hpPoints ?? 0) 1000000
                   max_hp_points = Read-CombatNumber ($_.maxHpPoints ?? 0) 1000000 }
            })
            spells = @($sample.spells | Select-Object -First 12 | ForEach-Object {
                @{ id = Read-CombatNumber $_.id 1000000; base_id = Read-CombatNumber $_.baseId 1000000
                   role = if ($_.role -cin @('damage','heal','control','defense','movement')) { $_.role } else { 'unknown' }
                   cast_ms = Read-CombatNumber $_.castMs 60000; mana_cost = Read-CombatNumber $_.cost 100000
                   duration_ms = Read-CombatNumber ($_.durationMs ?? 0) 86400000
                   cooldown_ms = Read-CombatNumber $_.cooldownMs 3600000; safe_cast = $_.safe -eq $true
                   base_effects = @($_.effects | Where-Object { $_.kind -cin @('heal','damage','periodic_heal','periodic_damage') } |
                       Select-Object -First 3 | ForEach-Object {
                           @{ kind = $_.kind; dbc_base = Read-CombatNumber $_.dbcBase 1000000; tick_ms = Read-CombatNumber $_.tickMs 60000 }
                       }) }
            })
            consumables = @($sample.consumables | Where-Object { $_.kind -cin @('Potion','Flask') } |
                Select-Object -First 12 | ForEach-Object {
                @{ id = Read-CombatNumber $_.id 1000000; kind = $_.kind; count = Read-CombatNumber $_.count 10000
                   cooldown_ms = Read-CombatNumber $_.cooldownMs 3600000; usable = $_.usable -eq $true }
            })
        }
        return $result
    } catch { return }
}

function Get-RunState([IO.FileInfo]$Log) {
    $state = [ordered]@{
        phase = 'unknown'
        worker = 'unknown'
        last_block = 'none_reported'
        looted_in_excerpt = $false
        obstacle_reported = [bool]$ObstacleReported
        progress_stalled = $false
        combat = $null
        inventory = $null
    }

    foreach ($line in (Get-Content -LiteralPath $Log.FullName -Tail 180)) {
        switch -Regex ($line) {
            '^\[[\d:.]+\] \[N\] Starting the bot\.$' {
                $state.worker = 'running'
                $state.phase = 'starting'
                $state.last_block = 'none_reported'
                $state.looted_in_excerpt = $false
                $state.progress_stalled = $false
                $state.combat = $null
                $state.inventory = $null
            }
            '^\[[\d:.]+\] \[D\] \[HardcoreInventory\] (\{.{1,1024}\})$' {
                try {
                    $bags = $Matches[1] | ConvertFrom-Json -Depth 3
                    $state.inventory = @{
                        free_slots = Read-CombatNumber $bags.free 200
                        free_normal_slots = Read-CombatNumber $bags.freeNormal 200
                        grey_candidates = Read-CombatNumber $bags.grey 200
                        level = Read-CombatNumber $bags.level 80
                        training_due = $bags.trainingDue -eq $true
                        nearby_vendor_yards = if ($null -ne $bags.vendorYards) { Read-CombatNumber $bags.vendorYards 250 } else { $null }
                        map_id = Read-CombatNumber $bags.map 10000
                        zone_id = Read-CombatNumber $bags.zone 10000
                        in_town = $bags.inTown -eq $true
                    }
                } catch { }
            }
            '^\[[\d:.]+\] \[D\] \[HardcoreCombat\] (\{.+\})$' {
                $snapshot = Read-CombatSnapshot $Matches[1]
                if ($snapshot) {
                    $state.combat = $snapshot
                    $state.phase = 'combat'
                    $state.progress_stalled = $false
                    if ($snapshot.action -eq 'Retreat') { $state.last_block = 'combat_safety' }
                }
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (opening on|fighting) [0-9]+' {
                $state.phase = 'combat'
                $state.progress_stalled = $false
            }
            '^\[[\d:.]+\] \[N\] Looting ' {
                $state.phase = 'looting'
                $state.combat = $null
                $state.looted_in_excerpt = $true
                $state.progress_stalled = $false
            }
            '^\[[\d:.]+\] \[D\] Activity: Moving to hotspot' {
                $state.phase = 'heading_to_objective'
                $state.combat = $null
                $state.progress_stalled = $false
            }
            '^\[[\d:.]+\] \[N\] \[TurnIn\] Turning in ' {
                $state.phase = 'heading_to_turn_in'
                $state.combat = $null
                $state.last_block = 'none_reported'
                $state.progress_stalled = $false
            }
            '^\[[\d:.]+\] \[D\] \[CompleteQuest\] QuestFrame.IsVisible: True' {
                $state.phase = 'turn_in_dialog_open'
                $state.progress_stalled = $false
            }
            '^\[[\d:.]+\] \[D\] \[FBE\] Advancing past \[ForcedQuestTurnIn .*\(IsDone=true\)' {
                $state.phase = 'turn_in_confirmed'
                $state.last_block = 'none_reported'
                $state.progress_stalled = $false
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] no movement progress' {
                $state.last_block = 'navigation'
                $state.progress_stalled = $true
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] local detour selected' {
                $state.progress_stalled = $false
                $state.last_block = 'none_reported'
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (navmesh boundary|navmesh could not verify|no usable step|path \(|step geometry rejected)' {
                $state.last_block = 'navigation'
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (aggro NPC|skipping pull for 25s:|pull not clear:|retreat until combat ends)' {
                $state.last_block = 'combat_safety'
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (temporary game state error|game state unavailable|telemetry or game API error)' {
                $state.last_block = 'game_state_error'
            }
            '^\[[\d:.]+\] \[N\] Bot stopping! Reason:' { $state.worker = 'stopping' }
            '^\[[\d:.]+\] \[D\] Worker thread exited cleanly' { $state.worker = 'stopped' }
        }
    }

    $Log.Refresh()
    $state.quiet_seconds = [int][Math]::Clamp(([DateTime]::UtcNow - $Log.LastWriteTimeUtc).TotalSeconds, 0, 3600)
    return $state
}

function Get-IncidentKind($State) {
    if ($State.quiet_seconds -gt 120) { return $null }
    if ($State.worker -in @('stopping', 'stopped') -and $State.last_block -ne 'none_reported') {
        return 'guard_stop'
    }
    if ($State.progress_stalled) { return 'movement_stalled' }
    if ($State.phase -eq 'combat' -and $State.combat.action -in @('Heal','Finish','Retreat')) { return "combat_$($State.combat.action.ToLowerInvariant())" }
    if ($State.phase -ne 'combat' -and $State.inventory) {
        if ($State.inventory.free_normal_slots -lt 2) { return 'inventory_pressure' }
        if ($State.inventory.training_due) { return 'class_training_due' }
        if ($State.inventory.in_town -and $State.inventory.grey_candidates -gt 0 -and $null -ne $State.inventory.nearby_vendor_yards) {
            return 'vendor_opportunity'
        }
    }
    if ($State.worker -eq 'running' -and $State.phase -in @('heading_to_turn_in', 'heading_to_objective') -and
        $State.quiet_seconds -ge 15) { return 'travel_quiet' }
    return $null
}

function Invoke-Decision([string]$Body) {
    try {
        return Invoke-RestMethod -Uri 'https://api.openai.com/v1/decisions' -Method Post `
            -Headers @{ Authorization = "Bearer $env:OPENAI_API_KEY" } -Body $body `
            -ContentType 'application/json' -TimeoutSec 20 -MaximumRedirection 0
    } catch {
        $status = $_.Exception.Response.StatusCode
        if ($status) { throw "OpenAI Decisions request failed (HTTP $([int]$status))." }
        throw 'OpenAI Decisions request failed before returning an HTTP status.'
    }
}

function Invoke-Advice($State, [string]$Incident) {
    $State.incident = $Incident
    $request = @{
        model = 'gpt-6-luna'
        input = ($State | ConvertTo-Json -Depth 8 -Compress)
        questions = @(@{
            type = 'choice'
            name = 'next_diagnostic'
            instructions = 'Recommend one next priority for a WoW quest bot from its observed state. For selling, compare free inventory slots with the vendor distance. Consider class training when an even-level bracket is due. An obstacle report is a player observation. Do not assume an unobserved condition or issue commands.'
            choices = $choices
        })
    }
    $body = $request | ConvertTo-Json -Depth 8
    if ($DryRun) { $body; return }

    $response = Invoke-Decision $body

    $answer = @($response.answers | Where-Object name -eq 'next_diagnostic')
    if ($answer.Count -ne 1) { throw 'OpenAI Decisions did not return one answer for next_diagnostic.' }
    $choice = $answer[0]
    if ($choice.type -eq 'refusal') {
        $result = [ordered]@{ advice = 'unavailable'; model = $request.model; state = $State }
    } else {
        $allowed = $choices | Where-Object value -CEQ $choice.choice
        $confidence = $choice.confidence
        if ($choice.type -ne 'choice' -or -not $allowed -or $confidence -isnot [ValueType] -or
            -not [double]::IsFinite($confidence) -or $confidence -lt 0 -or $confidence -gt 1) {
            throw 'OpenAI Decisions returned an invalid advice choice or confidence.'
        }
        $result = [ordered]@{
            advice = $choice.choice
            next_check = $allowed.description
            confidence = $confidence
            model = $request.model
            state = $State
        }
    }
    $result.timestamp = [DateTime]::UtcNow.ToString('o')
    $entry = $result | ConvertTo-Json -Depth 6 -Compress
    Add-Content -LiteralPath (Join-Path $directory.FullName 'HardcoreAdvisor.jsonl') -Value $entry -Encoding utf8
    $entry
}

function Read-TravelLocation($Point) {
    $coordinates = [ordered]@{ x = $Point.X; y = $Point.Y; z = $Point.Z }
    foreach ($value in $coordinates.Values) {
        if ($value -isnot [ValueType] -or $value -is [bool] -or -not [double]::IsFinite($value) -or [Math]::Abs($value) -gt 100000) {
            throw 'Invalid game-world coordinate.'
        }
    }
    return $coordinates
}

function Get-DetourOffer {
    $file = Get-Item -LiteralPath (Join-Path $detourFolder 'detour-request.json') -ErrorAction SilentlyContinue
    if (-not $file -or $file.Length -gt 2048) { return }
    try {
        $offer = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        $id = [Guid]$offer.Id
        $expires = [DateTimeOffset]$offer.ExpiresAt
        $now = [DateTimeOffset]::UtcNow
        if ($id -eq [Guid]::Empty -or $expires -le $now -or ($expires - $now).TotalSeconds -gt 5) { return }
        if (@($offer.Options).Count -ne 2) { return }
        $options = @{}
        foreach ($option in $offer.Options) {
            if ($option.Choice -cnotin @('left', 'right') -or $options.ContainsKey($option.Choice)) { return }
            $length = [double]$option.StepYards
            $forward = [double]$option.ForwardYards
            if (-not [double]::IsFinite($length) -or -not [double]::IsFinite($forward) -or
                $length -lt 2 -or $length -gt 9.1 -or [Math]::Abs($forward) -gt 9.1) { return }
            $options[$option.Choice] = @{ step_yards = $length; forward_yards = $forward }
        }
        $context = $null
        if ($offer.Context) {
            $travel = $offer.Context
            if ($travel.Blocker -cnotin @('path','navmesh','geometry','aggro','no_displacement')) { return }
            $context = @{
                map_id = Read-CombatNumber $travel.Map 10000
                zone_id = Read-CombatNumber $travel.Zone 10000
                origin = Read-TravelLocation $travel.Origin
                goal = Read-TravelLocation $travel.Goal
                goal_yards = Read-CombatNumber $travel.GoalYards 100000
                task = if ($travel.Task -cin @('QuestPickUp','QuestTurnIn','Loot','Kill','Sell')) { $travel.Task } else { 'Travel' }
                blocker = $travel.Blocker
                blocker_npc = Read-CombatNumber $travel.BlockerEntry 1000000
                attempt = Read-CombatNumber $travel.Attempt 8
            }
        }
        return @{ Id = $id; Expires = $expires; Options = $options; Context = $context }
    } catch {
        return
    }
}

function Invoke-DetourChoice($Offer) {
    $request = @{
        model = 'gpt-6-luna'
        input = (@{ options = $Offer.Options; travel = $Offer.Context } | ConvertTo-Json -Compress -Depth 6)
        questions = @(@{
            name = 'detour'
            type = 'choice'
            instructions = 'Both first steps passed local terrain and threat checks. Use the game-world location, current goal, blocker and step measurements to choose a side with useful progress. Only select a listed side.'
            choices = @(@{value='left';description='Use the verified left side step.'},
                        @{value='right';description='Use the verified right side step.'})
        })
    }
    $body = $request | ConvertTo-Json -Depth 8
    if ($DryRun) { $body; return }
    $response = Invoke-Decision $body
    $answer = @($response.answers | Where-Object name -eq 'detour')
    if ($answer.Count -ne 1 -or $answer[0].type -ne 'choice' -or
        $answer[0].choice -cnotin @('left', 'right') -or [DateTimeOffset]::UtcNow -ge $Offer.Expires) { return }

    $reply = @{ Id = $Offer.Id; Choice = $answer[0].choice }
    $path = Join-Path $detourFolder 'detour-response.json'
    $temporary = "$path.$($Offer.Id).$PID.tmp"
    try {
        $reply | ConvertTo-Json -Compress | Set-Content -LiteralPath $temporary -Encoding utf8NoBOM
        [IO.File]::Move($temporary, $path, $true)
    } finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    }
    $entry = @{ timestamp = [DateTime]::UtcNow.ToString('o'); model = $request.model; detour = $reply.Choice; travel = $Offer.Context } |
        ConvertTo-Json -Compress -Depth 6
    Add-Content -LiteralPath (Join-Path $directory.FullName 'HardcoreAdvisor.jsonl') -Value $entry -Encoding utf8
    $entry
}

$deadline = [DateTime]::UtcNow.AddMinutes(15)
$previousEpisode = $null
$decisions = 0
$previousOffer = [Guid]::Empty
$nextLogRead = [DateTimeOffset]::MinValue
do {
    if ($ChooseDetours) {
        $offer = Get-DetourOffer
        if ($offer -and $offer.Id -ne $previousOffer) {
            $previousOffer = $offer.Id
            Invoke-DetourChoice $offer
            $decisions++
            if ($decisions -ge $MaxDecisions) { return }
        }
        if ([DateTimeOffset]::UtcNow -lt $nextLogRead) {
            Start-Sleep -Milliseconds 400
            continue
        }
    }

    $nextLogRead = [DateTimeOffset]::UtcNow.AddSeconds(2)
    $log = Get-ChildItem -LiteralPath $directory.FullName -File -Filter '*.log' |
        Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
    if ($log) {
        $state = Get-RunState $log
        if (-not $Watch) { Invoke-Advice $state 'manual'; return }
        $incident = Get-IncidentKind $state
        if (-not $incident) {
            $previousEpisode = $null
        } else {
            $episode = "$($log.Name)|$($state.phase)|$($state.last_block)|$incident"
            if ($episode -ne $previousEpisode) {
                Invoke-Advice $state $incident
                $previousEpisode = $episode
                $decisions++
                if ($decisions -ge $MaxDecisions) { return }
            }
        }
    } elseif (-not $Watch) {
        throw 'No CopilotBuddy runtime log was found in the selected directory.'
    }
    if ($ChooseDetours) { Start-Sleep -Milliseconds 400 } else { Start-Sleep -Seconds 2 }
} while ([DateTime]::UtcNow -lt $deadline)

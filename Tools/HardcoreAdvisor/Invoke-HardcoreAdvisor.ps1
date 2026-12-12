[CmdletBinding()]
param(
    [string]$LogDirectory = '.\Logs',
    [switch]$ObstacleReported,
    [switch]$DryRun,
    [switch]$Watch,
    [switch]$Continuous,
    [switch]$ChooseDetours,
    [switch]$DetoursOnly,
    [ValidateRange(1, 2147483647)][int]$RuntimePid,
    [ValidateRange(1, 20)]
    [int]$MaxDecisions = 3
)

$ErrorActionPreference = 'Stop'
$directory = Get-Item -LiteralPath $LogDirectory
if (-not $DryRun -and [string]::IsNullOrWhiteSpace($env:OPENAI_API_KEY)) {
    throw 'Set OPENAI_API_KEY in this PowerShell session or use -DryRun.'
}

if ($ChooseDetours -and -not $Watch) { throw '-ChooseDetours requires -Watch.' }
if ($Continuous -and -not $Watch) { throw '-Continuous requires -Watch.' }
if ($DetoursOnly -and -not $ChooseDetours) { throw '-DetoursOnly requires -ChooseDetours.' }
$detourFolder = Join-Path $directory.Parent.FullName 'Hardcore'
$detourDirections = @('forward','front_left','left','back_left','back','back_right','right','front_right')
$questRouteTasks = @('QuestPickUp','QuestTurnIn','QuestObjective')

$choices = @(
    @{ value = 'inspect_travel_progress'; description = 'The character is travelling and appears stalled. Compare actual position changes against the intended move.' }
    @{ value = 'inspect_quest_interaction'; description = 'A quest dialog opened, but completion has not been confirmed. Inspect interaction and quest completion.' }
    @{ value = 'inspect_hardcore_guard'; description = 'A safety veto or retreat is reported. Inspect the specific guard reason and available alternatives.' }
    @{ value = 'review_cast_window'; description = 'Compare health loss, latency and cast duration. Check a shorter spell, melee or retreat if the longer cast does not fit.' }
    @{ value = 'review_consumables'; description = 'Check tagged potions and flasks for usability and cooldown. Consider their role along with the current health, mana and combat pressure.' }
    @{ value = 'visit_vendor_now'; description = 'The bags are blocking progress or a nearby vendor makes immediate grey-item sale efficient. Resume the quest after freeing slots.' }
    @{ value = 'defer_vendor_visit'; description = 'The bags have sufficient room and the merchant is a detour. Keep working on the quest and sell when a vendor is closer.' }
    @{ value = 'check_class_training'; description = 'A new even-level bracket is due for class training. Check for a reachable class trainer and available services before more leveling.' }
    @{ value = 'scan_local_vendors'; description = 'The vendor was absent or its approach was blocked. Prefer another live, friendly vendor whose approach is verified.' }
    @{ value = 'check_vendor_database'; description = 'No suitable live merchant has a verified approach. Look for another reachable merchant in the zone database and verify it against the live world.' }
    @{ value = 'scan_ready_turnin'; description = 'Recheck completed quests and nearby live, friendly turn-in NPCs. Continue only when a reachable NPC and matching quest are confirmed.' }
    @{ value = 'scan_catalog_quests'; description = 'Expand one search for friendly live quest givers offering a known catalog quest. Keep level, current objective and route safety checks.' }
    @{ value = 'rescan_neutral_xp'; description = 'Recheck the nearby live neutral targets and reachable profile hotspots for experience. Keep existing combat and route safety checks.' }
    @{ value = 'probe_shallow_route'; description = 'Keep the quest destination and check shorter candidate steps with smaller changes in elevation.' }
    @{ value = 'probe_contour_route'; description = 'Keep the quest destination and check lateral candidate steps along the terrain before regaining forward progress.' }
    @{ value = 'probe_surroundings'; description = 'Keep the quest destination and survey all local directions for a verified approach, including behind the current position.' }
    @{ value = 'observe_existing_action'; description = 'Evidence shows normal progress or is too limited. Continue observation without assuming a cause.' }
)
$recoveryChoices = @{
    vendor_unseen = @('scan_local_vendors','check_vendor_database')
    quest_scan_idle = @('scan_ready_turnin')
    quest_catalog_idle = @('scan_catalog_quests','scan_ready_turnin')
    experience_route_idle = @('rescan_neutral_xp')
    quest_route_blocked = @('probe_shallow_route','probe_contour_route','probe_surroundings')
}
$incidentOnlyChoices = @($recoveryChoices.Values | ForEach-Object { $_ })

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
        last_confirmed_progress = $null
        quest_route = $null
        combat = $null
        inventory = $null
    }

    foreach ($line in (Get-Content -LiteralPath $Log.FullName -Tail 180)) {
        switch -Regex ($line) {
            '^\[([\d:.]+)\] \[(?:N|D)\] (?:Starting the bot\.|Cleared POI - Reason Finished looting|\[FBE\] Advancing past \[ForcedQuestTurnIn .*\(IsDone=true\)|\[Hardcore\] (?:vendor sold items|checked available druid spells))' {
                $state.last_confirmed_progress = $Matches[1]
            }
            '^\[[\d:.]+\] \[N\] Starting the bot\.$' {
                $state.worker = 'running'
                $state.phase = 'starting'
                $state.last_block = 'none_reported'
                $state.looted_in_excerpt = $false
                $state.progress_stalled = $false
                $state.combat = $null
                $state.inventory = $null
                $state.quest_route = $null
            }
            '^\[[\d:.]+\] \[D\] \[HardcoreInventory\] (\{.{1,2048}\})$' {
                try {
                    $bags = $Matches[1] | ConvertFrom-Json -Depth 4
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
                        mode = if ($bags.mode -cin @('Questing','NeutralExperience')) { $bags.mode } else { 'unknown' }
                        task = if ($bags.task -cin ($questRouteTasks + @('Quest','Sell','Train','Loot','Kill','Travel','None'))) { $bags.task } else { 'unknown' }
                        goal_yards = if ($null -ne $bags.goalYards) { Read-CombatNumber $bags.goalYards 2500 } else { $null }
                        missing_vendor = Read-CombatNumber ($bags.missingVendor ?? 0) 1000000
                        body_radius_yards = Read-CombatNumber ($bags.radius ?? 0) 20
                        body_height_yards = Read-CombatNumber ($bags.height ?? 0) 20
                        nearby_service_npcs = @($bags.actors | Where-Object { $_.kind -cin @('vendor','trainer','quest_giver') } |
                            Select-Object -First 10 | ForEach-Object {
                                @{ id = Read-CombatNumber $_.id 1000000; distance = Read-CombatNumber $_.distance 100
                                   kind = $_.kind; visible = $_.visible -eq $true }
                            })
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
                $state.last_block = 'none_reported'
            }
            '^\[[\d:.]+\] (?:\[D\] Activity: Moving to hotspot|\[N\] \[Hardcore\] (?:moving to a verified (?:neutral )?experience hotspot|selecting neutral experience target))' {
                $state.phase = 'heading_to_objective'
                $state.combat = $null
                $state.progress_stalled = $false
                $state.last_block = 'none_reported'
            }
            '^\[[\d:.]+\] \[N\] (?:\[TurnIn\] Turning in |\[Hardcore\] (?:checking nearby turn-in NPC|prioritizing completed quest))' {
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
            '^\[[\d:.]+\] \[(?:D|N)\] \[HardcoreRoute\] (\{.{1,1536}\})$' {
                $state.quest_route = Read-QuestRoute $Matches[1]
                $state.phase = if ($state.quest_route) { 'quest_route_blocked' } else { 'heading_to_objective' }
                $state.combat = $null
                $state.last_block = 'navigation'
                $state.progress_stalled = $true
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (?:no movement progress|quest approach stalled|.+; no verified local detour)' {
                $state.last_block = 'navigation'
                $state.progress_stalled = $true
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] local detour selected' {
                $state.progress_stalled = $false
                $state.last_block = 'none_reported'
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (navmesh boundary|navmesh could not verify|no usable step|path \(|step geometry rejected|body clearance blocked)' {
                $state.last_block = 'navigation'
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (quest profile complete; watching for verified quest turn-ins|waiting for a suitable active or offered catalog quest|no verified neutral experience target or hotspot|deferring blocked experience hotspot|bags full; (?:the database merchant is unavailable|merchant NPC [0-9]+ (?:unavailable|route blocked)|no nearby merchant with a verified approach))' {
                $state.phase = switch -Wildcard ($Matches[1]) {
                    'quest profile complete*' { 'quest_scan_idle' }
                    'waiting for a suitable active or offered catalog quest' { 'quest_catalog_idle' }
                    'bags full*' { 'vendor_unseen' }
                    default { 'experience_route_idle' }
                }
                $state.combat = $null
                $state.last_block = if ($state.phase -in @('quest_scan_idle','quest_catalog_idle')) { 'none_reported' } else { $state.phase }
                $state.progress_stalled = $false
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (vendor sold items|found live merchant NPC|routing to vendor NPC|switched to (?:Neutral Experience|Balance Questing))' {
                $state.phase = 'maintenance_or_mode_change'
                $state.combat = $null
                $state.last_block = 'none_reported'
                $state.progress_stalled = $false
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (aggro NPC|skipping pull for 25s:|pull not clear:|retreat until combat ends)' {
                $state.last_block = 'combat_safety'
            }
            '^\[[\d:.]+\] \[N\] \[Hardcore\] (temporary game state error|game state unavailable|telemetry or game API error)' {
                $state.last_block = 'game_state_error'
            }
            '^\[[\d:.]+\] \[N\] Bot stopping! Reason: (.*)$' {
                $state.worker = 'stopping'
                if ($Matches[1] -notlike 'Hardcore:*') { $state.last_block = 'none_reported' }
            }
            '^\[[\d:.]+\] \[D\] Worker thread exited cleanly' { $state.worker = 'stopped' }
        }
    }

    if ($state.worker -eq 'unknown' -and ($state.inventory -or $state.phase -ne 'unknown')) { $state.worker = 'running' }
    $Log.Refresh()
    $state.quiet_seconds = [int][Math]::Clamp(([DateTime]::UtcNow - $Log.LastWriteTimeUtc).TotalSeconds, 0, 3600)
    return $state
}

function Get-IncidentKind($State) {
    if ($State.quiet_seconds -gt 120) { return $null }
    if ($State.worker -in @('stopping', 'stopped')) {
        if ($State.last_block -in @('navigation','combat_safety','game_state_error')) { return 'guard_stop' }
        return $null
    }
    if ($State.progress_stalled) {
        if ($State.phase -eq 'quest_route_blocked' -and $State.quest_route) { return 'quest_route_blocked' }
        return 'movement_stalled'
    }
    if ($State.phase -eq 'combat' -and $State.combat.action -in @('Heal','Finish','Retreat')) { return "combat_$($State.combat.action.ToLowerInvariant())" }
    if ($State.phase -ne 'combat' -and $State.inventory) {
        if ($State.inventory.free_normal_slots -lt 2 -and ($State.phase -eq 'vendor_unseen' -or $State.inventory.missing_vendor -gt 0)) {
            return 'vendor_unseen'
        }
        if ($State.inventory.free_normal_slots -lt 2) { return 'inventory_pressure' }
        if ($State.phase -in @('quest_scan_idle','quest_catalog_idle','experience_route_idle')) { return $State.phase }
        if ($State.inventory.training_due) { return 'class_training_due' }
        if ($State.inventory.in_town -and $State.inventory.grey_candidates -gt 0 -and $null -ne $State.inventory.nearby_vendor_yards) {
            return 'vendor_opportunity'
        }
    }
    if ($State.worker -eq 'running' -and $State.phase -in @('heading_to_turn_in', 'heading_to_objective') -and
        $State.quiet_seconds -ge 15) { return 'travel_quiet' }
    return $null
}

function Invoke-Decision([string]$Body, [int]$TimeoutSeconds = 20) {
    try {
        return Invoke-RestMethod -Uri 'https://api.openai.com/v1/decisions' -Method Post `
            -Headers @{ Authorization = "Bearer $env:OPENAI_API_KEY" } -Body $body `
            -ContentType 'application/json' -TimeoutSec $TimeoutSeconds -MaximumRedirection 0
    } catch {
        $status = $_.Exception.Response.StatusCode
        if ($status) { throw "OpenAI Decisions request failed (HTTP $([int]$status))." }
        throw 'OpenAI Decisions request failed before returning an HTTP status.'
    }
}

function Invoke-Advice($State, [string]$Incident, [IO.FileInfo]$Log) {
    $State.incident = $Incident
    $observedLogWrite = $Log.LastWriteTimeUtc.ToString('o')
    $available = if ($recoveryChoices.ContainsKey($Incident)) {
        @($choices | Where-Object value -cin ($recoveryChoices[$Incident] + 'observe_existing_action'))
    } else {
        @($choices | Where-Object value -cnotin $incidentOnlyChoices)
    }
    $request = @{
        model = 'gpt-6-luna'
        input = ($State | ConvertTo-Json -Depth 8 -Compress)
        questions = @(@{
            type = 'choice'
            name = 'next_diagnostic'
            instructions = 'Select a listed priority justified by the recorded state. For a missing merchant, compare visible friendly vendors with another database location. For a blocked quest route, use the observed blocker, destination and elevation difference to choose a route-probing strategy. The client verifies each step. Preserve the selected mode and current task. An obstacle report is a player observation. Do not infer unobserved details.'
            choices = @($available)
        })
    }
    $body = $request | ConvertTo-Json -Depth 8
    if ($DryRun) { $body; return }

    $response = Invoke-Decision $body $(if ($Watch) { 8 } else { 20 })

    $answer = @($response.answers | Where-Object name -eq 'next_diagnostic')
    if ($answer.Count -ne 1) { throw 'OpenAI Decisions did not return one answer for next_diagnostic.' }
    $choice = $answer[0]
    if ($choice.type -eq 'refusal') {
        $result = [ordered]@{ advice = 'unavailable'; model = $request.model; state = $State }
    } else {
        $allowed = $available | Where-Object value -CEQ $choice.choice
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
    $result.source_log = $Log.Name
    $result.source_log_last_write_utc = $observedLogWrite
    $routeAction = $result.advice -cin $recoveryChoices.quest_route_blocked
    $scope = if ($routeAction) { $State.quest_route } else { $State.inventory }
    $publishable = @('visit_vendor_now','defer_vendor_visit','check_class_training') + $incidentOnlyChoices
    $current = if ($ChooseDetours -and $scope -and $State.worker -eq 'running' -and $result.advice -cin $publishable) {
        Get-RunState $Log
    }
    $sameScope = if ($routeAction) {
        $current.quest_route -and (Get-QuestRouteKey $current.quest_route) -ceq (Get-QuestRouteKey $scope) -and
            $current.quest_route.blocker -eq $scope.blocker
    } else {
        $current.inventory -and $current.inventory.map_id -eq $scope.map_id -and
            $current.inventory.zone_id -eq $scope.zone_id -and $current.inventory.level -eq $scope.level -and
            $current.inventory.mode -eq $scope.mode -and $current.inventory.free_normal_slots -eq $scope.free_normal_slots -and
            $current.inventory.missing_vendor -eq $scope.missing_vendor
    }
    if ($current.worker -eq 'running' -and $current.quiet_seconds -lt 15 -and (Get-IncidentKind $current) -eq $Incident -and
        $sameScope) {
        $hint = @{ Id=[Guid]::NewGuid(); ExpiresAt=[DateTimeOffset]::UtcNow.AddSeconds(12); Choice=$result.advice
                   Map=[uint32]$scope.map_id; Zone=[uint32]$scope.zone_id; Level=[int]$scope.level }
        if ($routeAction) { $hint.Goal = @{ X = $scope.goal.x; Y = $scope.goal.y; Z = $scope.goal.z } }
        $path = Join-Path $detourFolder 'priority-response.json'
        $temporary = "$path.$PID.tmp"
        try {
            $hint | ConvertTo-Json -Compress | Set-Content -LiteralPath $temporary -Encoding utf8NoBOM
            [IO.File]::Move($temporary, $path, $true)
            $result.hint_id = $hint.Id
        } finally {
            if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
        }
    }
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

function Read-QuestRoute([string]$Payload) {
    try {
        $record = ConvertFrom-Json -InputObject $Payload -Depth 4
        if ($record.task -cnotin $questRouteTasks -or
            $record.blocker -cnotin @('path','navmesh','navmesh_origin','geometry','body','aggro','no_displacement')) { return }
        $map = Read-CombatNumber $record.map 10000
        $zone = Read-CombatNumber $record.zone 10000
        $level = Read-CombatNumber $record.level 80
        $distance = Read-CombatNumber $record.goalYards 100000
        if ($map -ne $record.map -or $zone -ne $record.zone -or $level -ne $record.level -or
            $map % 1 -ne 0 -or $zone % 1 -ne 0 -or $level % 1 -ne 0 -or $level -lt 1 -or
            $distance -ne $record.goalYards) { return }
        $origin = Read-TravelLocation $record.origin
        $goal = Read-TravelLocation $record.goal
        return @{ map_id = $map; zone_id = $zone; level = $level; task = $record.task; blocker = $record.blocker
                  origin = $origin; goal = $goal; goal_yards = $distance; goal_rise_yards = [Math]::Round($goal.z - $origin.z, 1) }
    } catch { return }
}

function Get-QuestRouteKey($Route) {
    $goal = $Route.goal
    "$($Route.map_id)|$($Route.zone_id)|$($Route.level)|$($Route.task)|$($goal.x)|$($goal.y)|$($goal.z)"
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
        if (@($offer.Options).Count -notin @(2,3)) { return }
        $options = [ordered]@{}
        foreach ($option in $offer.Options) {
            if ($option.Choice -cnotin $detourDirections -or $options.Contains($option.Choice)) { return }
            $length = $option.StepYards
            $forward = $option.ForwardYards
            $rise = $option.RiseYards ?? 0
            foreach ($measurement in @($length,$forward,$rise)) {
                if ($measurement -isnot [ValueType] -or $measurement -is [bool] -or -not [double]::IsFinite($measurement)) { return }
            }
            if ($length -lt 2 -or $length -gt 9.1 -or [Math]::Abs([double]$forward) -gt 9.1 -or [Math]::Abs([double]$rise) -gt 3.1) { return }
            $options[$option.Choice] = @{ step_yards = $length; forward_yards = $forward; rise_yards = $rise }
        }
        $context = $null
        if ($offer.Context) {
            $travel = $offer.Context
            if ($travel.Blocker -cnotin @('path','navmesh','navmesh_origin','geometry','body','aggro','no_displacement')) { return }
            $context = @{
                map_id = Read-CombatNumber $travel.Map 10000
                zone_id = Read-CombatNumber $travel.Zone 10000
                origin = Read-TravelLocation $travel.Origin
                goal = Read-TravelLocation $travel.Goal
                goal_yards = Read-CombatNumber $travel.GoalYards 100000
                task = if ($travel.Task -cin ($questRouteTasks + @('Loot','Kill','Sell','NeutralExperience'))) { $travel.Task } else { 'Travel' }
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
    $available = @($Offer.Options.Keys | ForEach-Object {
        @{ value = $_; description = "Use the verified $($_ -replace '_',' ') sector relative to the original destination." }
    })
    $request = @{
        model = 'gpt-6-luna'
        input = (@{ options = $Offer.Options; travel = $Offer.Context } | ConvertTo-Json -Compress -Depth 6)
        questions = @(@{
            name = 'detour'
            type = 'choice'
            instructions = 'Every listed first step passed terrain and threat checks. Compare the goal, blocker and measured progress and elevation. Prefer a shallower step among similarly useful routes. A lateral or rear step may be useful if it leads around the blocker. Only select a listed direction.'
            choices = $available
        })
    }
    $body = $request | ConvertTo-Json -Depth 8
    if ($DryRun) { $body; return }
    $response = Invoke-Decision $body 4
    $answer = @($response.answers | Where-Object name -eq 'detour')
    if ($answer.Count -ne 1 -or $answer[0].type -ne 'choice' -or
        $answer[0].choice -cnotin $Offer.Options.Keys -or [DateTimeOffset]::UtcNow -ge $Offer.Expires) { return }
    $current = Get-DetourOffer
    if (-not $current -or $current.Id -ne $Offer.Id -or $current.Expires -ne $Offer.Expires -or
        $answer[0].choice -cnotin $current.Options.Keys) { return }

    $reply = @{ Id = $Offer.Id; Choice = $answer[0].choice }
    $path = Join-Path $detourFolder 'detour-response.json'
    $temporary = "$path.$($Offer.Id).$PID.tmp"
    try {
        $reply | ConvertTo-Json -Compress | Set-Content -LiteralPath $temporary -Encoding utf8NoBOM
        [IO.File]::Move($temporary, $path, $true)
    } finally {
        if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary }
    }
    $entry = @{ timestamp = [DateTime]::UtcNow.ToString('o'); model = $request.model; detour = $reply.Choice
                offer_id = $Offer.Id; travel = $Offer.Context } |
        ConvertTo-Json -Compress -Depth 6
    Add-Content -LiteralPath (Join-Path $directory.FullName 'HardcoreAdvisor.jsonl') -Value $entry -Encoding utf8
    $entry
}

function Invoke-WatchedDecision([scriptblock]$Action, [string]$Incident) {
    $run.succeeded = $false
    try {
        & $Action
        $run.succeeded = $true
        $run.completed++
    } catch {
        $run.nextApiAt = [DateTimeOffset]::UtcNow.AddSeconds(15)
        $reason = if ($_.Exception.Message -match '^OpenAI Decisions request failed \(HTTP (\d{3})\)\.$') {
            "HTTP $($Matches[1])"
        } else { $_.Exception.GetType().Name }
        Write-Warning "Decisions $Incident unavailable ($reason). Continuing observation with a 15-second cooldown."
    }
}

function Get-DetourEpisode($Offer) {
    $context = $Offer.Context
    $key = if ($context) {
        $goal = $context.goal
        "$($context.map_id)|$($context.zone_id)|$($context.task)|$($goal.x)|$($goal.y)|$($goal.z)"
    } else { 'unknown_goal' }
    $episode = $detourEpisodes[$key]
    if (-not $episode -or ($context -and ($episode.startDistance - $context.goal_yards) -ge 6)) {
        $episode = @{ attempts = 0; startDistance = $context.goal_yards }
        $detourEpisodes[$key] = $episode
    }
    return $episode
}

$deadline = [DateTime]::UtcNow.AddMinutes(15)
$run = @{ succeeded = $false; completed = 0; nextApiAt = [DateTimeOffset]::MinValue }
$episodeAttempts = @{}
$detourEpisodes = @{}
$episodeLog = $null
$progressMarker = $null
$previousOffer = [Guid]::Empty
$nextLogRead = [DateTimeOffset]::MinValue
$runtimeAbsentSince = $null
do {
    if ($RuntimePid -and -not (Get-Process -Id $RuntimePid -ErrorAction SilentlyContinue)) { return }
    $now = [DateTimeOffset]::UtcNow
    if ($ChooseDetours -and $now -ge $run.nextApiAt) {
        $offer = Get-DetourOffer
        if ($offer -and $offer.Id -ne $previousOffer) {
            $previousOffer = $offer.Id
            $detour = Get-DetourEpisode $offer
            if ($detour.attempts -lt 2) {
                $detour.attempts++
                Invoke-WatchedDecision { Invoke-DetourChoice $offer } 'detour'
                if (-not $Continuous -and $run.completed -ge $MaxDecisions) { return }
            }
        }
    }
    if ($DetoursOnly) {
        Start-Sleep -Milliseconds 400
        continue
    }
    if ($now -lt $nextLogRead) {
        Start-Sleep -Milliseconds 400
        continue
    }
    $nextLogRead = [DateTimeOffset]::UtcNow.AddSeconds(2)
    if ($Continuous) {
        if (Get-Process -Name CopilotBuddy,WoW -ErrorAction SilentlyContinue) { $runtimeAbsentSince = $null }
        elseif ($null -eq $runtimeAbsentSince) { $runtimeAbsentSince = $now }
        elseif (($now - $runtimeAbsentSince).TotalSeconds -ge 120) { return }
    }

    try {
        $log = Get-ChildItem -LiteralPath $directory.FullName -File -Filter '*.log' |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        $state = if ($log) { Get-RunState $log }
    } catch {
        if (-not $Watch) { throw }
        Write-Warning "The runtime log could not be read ($($_.Exception.GetType().Name)). Continuing observation."
        $state = $null
    }
    if (-not $Watch) {
        if (-not $state) { throw 'No CopilotBuddy runtime log was found in the selected directory.' }
        Invoke-Advice $state 'manual' $log
        return
    }
    if ($state) {
        if ($episodeLog -ne $log.Name -or ($state.last_confirmed_progress -and $progressMarker -ne $state.last_confirmed_progress)) {
            $episodeAttempts.Clear()
            if ($episodeLog) { $detourEpisodes.Clear() }
            $episodeLog = $log.Name
            $progressMarker = $state.last_confirmed_progress
        }
        $incident = Get-IncidentKind $state
        if ($incident -and [DateTimeOffset]::UtcNow -ge $run.nextApiAt -and
            -not ($incident -in @('movement_stalled','quest_route_blocked') -and $ChooseDetours -and (Get-DetourOffer))) {
            $episode = if ($incident -eq 'quest_route_blocked') { "$incident|$(Get-QuestRouteKey $state.quest_route)" } else {
                "$incident|$($state.inventory.map_id)|$($state.inventory.zone_id)|$($state.inventory.level)|$($state.inventory.mode)|$($state.inventory.missing_vendor)"
            }
            if ([int]$episodeAttempts[$episode] -lt 2) {
                $episodeAttempts[$episode] = [int]$episodeAttempts[$episode] + 1
                Invoke-WatchedDecision { Invoke-Advice $state $incident $log } $incident
                if ($run.succeeded) { $episodeAttempts[$episode] = 2 }
                if (-not $Continuous -and $run.completed -ge $MaxDecisions) { return }
            }
        }
    }
    if ($ChooseDetours) { Start-Sleep -Milliseconds 400 } else { Start-Sleep -Seconds 2 }
} while ($Continuous -or [DateTime]::UtcNow -lt $deadline)

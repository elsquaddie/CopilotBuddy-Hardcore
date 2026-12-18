-- Shared only within F2Observer. No actions, identifiers or messages are emitted.
local _, addon = ...
local Feral = {}
addon.Feral = Feral

local eventCode = {
    SWING_DAMAGE = 1, SWING_MISSED = 2, SPELL_DAMAGE = 3, SPELL_MISSED = 4,
    SPELL_PERIODIC_DAMAGE = 5, SPELL_PERIODIC_MISSED = 6
}
local family = {[1079]=25,[9492]=25,[1822]=24,[1082]=0,[3029]=0,[5221]=0}
local period = {[24]=3000,[25]=2000}
local floor, min, max = math.floor, math.min, math.max

-- Combat log argument positions are specific to build 12340.
function Feral.Fact(_, event, source, _, _, dest, _, _, first, _, _, amount)
    local code = eventCode[event]
    if not code or not source or not dest or source ~= UnitGUID("player")
        or dest ~= UnitGUID("target") then return end
    if code > 2 and not family[first] then return end
    local damage = code % 2 == 0 and 0 or (code == 1 and first or amount)
    if type(damage) ~= "number" or damage < 0 or damage > 1000000 then return end
    return {code, code > 2 and first or 0, floor(damage)}
end

-- Absolute target HP and observed tick amounts. In simulation the supplied
-- window can be a known time to help. Unknown neighbours provide no deadline.
function Feral.LethalBefore(hp, window, impact, bleeds)
    if not window or window < 0 then return nil end
    if impact >= hp then return 0 end
    local damage = {}
    for _, bleed in ipairs(bleeds) do
        for at = bleed.next, min(window, bleed.remains), bleed.period do
            damage[at] = (damage[at] or 0) + bleed.amount
        end
    end
    local times = {}
    for t in pairs(damage) do times[#times+1] = t end
    table.sort(times)
    hp = hp - impact
    for _, t in ipairs(times) do
        hp = hp - damage[t]
        if hp <= 0 then return t end
    end
end

local function debuffs(row)
    local rip, rake = GetSpellInfo(1079), GetSpellInfo(1822)
    if not rip or not rake then return end
    local timers = {[24]=1,[25]=1}
    for i=1,40 do
        local name, _, _, _, _, _, expires, caster = UnitDebuff("target", i)
        if not name then break end
        if name == rip or name == rake then
            if not caster then return end
            if caster == "player" then
                if not expires or expires <= 0 then return end
                timers[name == rip and 25 or 24] = 1 + min(60000,max(0,floor((expires-GetTime())*1000)))
            end
        end
    end
    row[24], row[25] = timers[24], timers[25]
end

local function life(state, ms, health)
    local history = state.history
    if history[1] and history[#history][2] < health then history = {}; state.history = history end
    while history[1] and history[1][1] < ms - 3000 do table.remove(history,1) end
    if not history[1] or ms - history[#history][1] >= 75 then
        history[#history+1] = {ms,health}
    end
    local drops = 0
    for i = 2,#history do
        if history[i][2] < history[i-1][2] then drops = drops + 1 end
    end
    -- Do not extrapolate a single opening critical hit.
    local span = ms - history[1][1]
    if drops < 2 or span < 600 then return 0 end
    return max(1,min(60000,floor(health * span / (history[1][2] - health))))
end

local function retreat(state, learned, row, melee)
    local speed, selfSpeed = GetUnitSpeed("target"), GetUnitSpeed("player")
    -- Target serials are not identities. Selecting the same creature again
    -- increments the serial, so compare GUIDs in the transient session only.
    local guid = UnitGUID("target")
    if not guid or not speed or not selfSpeed or melee == nil then
        state.stillInReach = false
        return 0
    end
    local ms, entry, hp = row[2], row[7], row[8]
    local prior = learned[entry]
    if speed <= 0 then state.leaving = nil end
    if hp <= 40 and speed > 0 and selfSpeed == 0 and state.stillInReach and melee == 0 then
        state.leaving = ms
        learned[entry] = {guid, hp}
    end
    state.stillInReach = melee == 1 and selfSpeed == 0
    if state.leaving and ms - state.leaving <= 2000 and hp <= 40 then return 1 end
    -- Anticipate one more comparable hit only after a distinct observed NPC
    -- of this entry moved from melee to out of reach in the same session.
    if prior and prior[1] ~= guid and hp <= min(40,prior[2]+10) then return 3 end
    return 2
end

local function record(state,row)
    local ms, code, id, amount = row[2],row[28],row[29],row[30]
    local cast = family[row[12]]
    if cast and cast > 0 then
        -- CLEU miss may precede UNIT_SPELLCAST_SUCCEEDED in this frame.
        local missed = state.miss[row[12]]
        if not missed or ms-missed > 250 then state.pending[cast] = ms end
        state.miss[row[12]] = nil
    end
    if code == 1 or code == 2 then
        local seconds = UnitAttackSpeed("player")
        if seconds and seconds > 0 then state.swing = ms + floor(seconds * 1000) end
        if code == 1 then
            state.swings = state.swings + 1
            state.low = min(state.low,amount)
        end
    elseif code == 3 then
        state.hits[id] = min(state.hits[id] or amount,amount)
    elseif code == 4 then
        state.miss[id] = ms
        state.pending[family[id]] = nil
    elseif code == 5 then
        local key = family[id]
        state.ticks[key] = min(state.ticks[key] or amount,amount)
    elseif code == 6 then
        state.ticks[family[id]] = nil
    end
    if state.swing and state.swing > ms and state.swing-ms < 60000 then row[27] = 1 + state.swing-ms end
end

local state, learned
function Feral.Reset()
    state, learned = nil, {}
end

function Feral.Observe(row,melee)
    if not state or state.serial ~= row[20] or row[2]-state.ms > 250 or row[5] == 0 or row[6] == 1 then
        state = {serial=row[20],history={},swings=0,low=math.huge,ticks={},hits={},pending={},miss={}}
    end
    state.ms = row[2]
    if row[7] == 0 then return end
    row[32] = min(10000000,UnitHealth("target"))
    if row[15] == 0 or UnitPowerType("player") ~= 3 then return end
    local _, name, active = GetShapeshiftFormInfo(row[15])
    if not active or not name or name ~= GetSpellInfo(768) then return end
    local energy, combo = UnitPower("player",3), GetComboPoints("player","target")
    if not energy or energy < 0 or energy > 100 or not combo or combo < 0 or combo > 5 then return end
    row[22],row[23] = energy+1,combo+1
    if row[5] == 0 or row[8] == 0 or row[9] == 1 then return end
    record(state,row)
    debuffs(row)
    row[26] = life(state,row[2],row[32])
    row[33] = retreat(state,learned,row,melee())
end

local function due(bleeds, key, remains, amount)
    if amount and remains > 0 then
        local interval = period[key]
        bleeds[#bleeds+1] = {next=(remains-1)%interval+1,remains=remains,period=interval,amount=amount}
    end
end

local function vacant(row,key)
    local last = state.pending[key]
    return row[key] == 1 and (not last or row[2]-last >= 1500)
end

function Feral.Choose(row, slots, available, deadline)
    if row[5] == 0 or row[3] < 70 or row[22] == 0 or row[23] == 0 or row[24] == 0
        or row[25] == 0 or row[32] == 0 then return 0 end
    local level = UnitLevel("target")
    local fleeing = row[33] == 1 or row[33] == 3
    if not level or level < 1 or level > row[14] or UnitClassification("target") ~= "normal"
        or not (UnitIsUnit("targettarget","player") or row[33] == 1) then return 0 end
    local energy, combo, hp, ttl = row[22]-1,row[23]-1,row[32],row[26]
    local finisher = slots[9492] and 9492 or 1079
    local builder = slots[3029] and 3029 or 1082
    local strike = available(builder,energy,45)
    local rake = vacant(row,24) and available(1822,energy,40)
    local rip = combo > 0 and vacant(row,25) and available(finisher,energy,30)
    local ticks = {}
    for key=24,25 do due(ticks,key,row[key]-1,state.ticks[key]) end
    local nextSwing = row[27]-1
    if deadline and Feral.LethalBefore(hp,deadline,0,ticks) then return 0,4 end
    if row[33] == 2 and energy < 95 then
        local window = min(deadline or 350,350)
        if nextSwing > 0 and nextSwing <= window and state.swings >= 2 and IsCurrentSpell(6603) then
            ticks[#ticks+1] = {next=nextSwing,remains=nextSwing,period=1,amount=state.low}
        end
        if #ticks > 0 and Feral.LethalBefore(hp,window,0,ticks) then return 0,4 end
    end
    local immediate, rakeHit, tick = state.hits[builder], state.hits[1822], state.ticks[24]
    if rake and rakeHit and rakeHit >= hp then return 1822,fleeing and 5 or 2 end
    if strike and immediate and immediate >= hp then return builder,1 end
    -- A fleeing target can keep taking periodic damage after leaving range.
    if fleeing then
        if rip and combo >= 2 and (not deadline or deadline >= 2000) then return finisher,6 end
        if rake and (not deadline or deadline >= 3000) then return 1822,5 end
        if rip and (not deadline or deadline >= 2000) then return finisher,6 end
    elseif ttl > 0 then
        if rip and combo >= 4 and ttl > 4000 then return finisher,3 end
        -- With an existing Rake, consider spending two points only when two
        -- ticks fit. A measured direct strike beats an unmeasured short finisher.
        if rip and combo >= 2 and row[24] > 1 and ttl > 4000 and (not strike or not immediate) then
            return finisher,3
        end
        if rake and ttl > period[24] then
            -- Rake has three 3s ticks. Discount ticks at or beyond projected death.
            -- Count only damage previously observed on this target.
            local count = min(3,floor((ttl-1)/period[24]))
            if strike and immediate and rakeHit and tick and
                (rakeHit + count*tick) * 45 < immediate * 40 then return builder,1 end
            return 1822,2
        end
    else
        return 0
    end
    if strike then return builder,1 end
    return 0
end

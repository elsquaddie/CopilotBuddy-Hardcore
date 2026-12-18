-- Passive only. GUIDs remain in memory until leaving the world.
local _, addon = ...
local Defense = {}
addon.Defense = Defense
local ids, nextID, attackers, losses, last, lastHit, lastStomp, lastRoots

function Defense.Reset()
    ids, nextID, attackers, losses = {}, 0, {}, {}
    last, lastHit, lastStomp, lastRoots = nil, nil, nil, nil
end

function Defense.Entry(guid)
    if type(guid) == "string" and #guid == 18 and guid:sub(1,6):upper() == "0XF130" then
        local value = tonumber(guid:sub(7,12),16)
        if value and value > 0 then return value end
    end
end

local function serial(guid)
    if not ids[guid] then
        nextID = nextID + 1
        ids[guid] = nextID
    end
    return ids[guid]
end

local codes = {
    SWING_DAMAGE=1, SWING_MISSED=2, RANGE_DAMAGE=3, SPELL_DAMAGE=3,
    RANGE_MISSED=4, SPELL_MISSED=4, SPELL_PERIODIC_DAMAGE=5,
    SPELL_CAST_START=6, SPELL_CAST_SUCCESS=7, SPELL_AURA_APPLIED=8,
    SPELL_AURA_REFRESH=8, SPELL_AURA_REMOVED=9, SPELL_INTERRUPT=10
}

-- Compare the localized reason only with known client constants. Never store text.
local failures = {
    [2]={"INTERRUPTED","INTERRUPTED_COMBAT"},
    [3]={"MOVING"}, [4]={"OUT_OF_RANGE","TOO_CLOSE"}, [5]={"LINE_OF_SIGHT"},
    [6]={"NOT_READY","SPELL_IN_PROGRESS","NOT_READY_YET"},
    [7]={"NO_POWER","NO_COMBO_POINTS","NO_ENDURANCE"},
    [8]={"ONLY_SHAPESHIFT","NOT_SHAPESHIFT","NOT_STANDING"},
    [9]={"STUNNED","SILENCED","PACIFIED","ROOTED","FLEEING","CONFUSED"},
    [10]={"BAD_TARGETS","TARGETS_DEAD","TARGET_FRIENDLY","TARGET_ENEMY","NO_VALID_TARGETS","UNIT_NOT_INFRONT"}
}
local function failure(reason)
    if type(reason) == "string" and reason ~= "" then
        for code, labels in pairs(failures) do
            for _, label in ipairs(labels) do
                if reason == _G["SPELL_FAILED_"..label] then return code end
            end
        end
    end
    return 1
end

-- WotLK CLEU: the eighth argument is destFlags, spell data begins at the ninth.
function Defense.Log(_, event, src, _, _, dest, _, _, first, _, _, value)
    if event == "UNIT_DIED" then
        if ids[dest] then return {12,dest} end
        return
    end
    local player = UnitGUID("player")
    if not player then return end
    if event == "SPELL_CAST_FAILED" and src == player then
        if type(first) == "number" and first > 0 and first <= 16777215 then
            return {11,nil,first,0,failure(value)}
        end
        return
    end
    local code = codes[event]
    if not code or dest ~= player or not Defense.Entry(src) then return end
    if code >= 3 and (type(first) ~= "number" or first <= 0 or first > 16777215) then return end
    if (code == 8 or code == 9) and value ~= "DEBUFF" then return end
    local amount = 0
    if code == 1 then amount = first elseif code == 3 or code == 5 then amount = value end
    if type(amount) ~= "number" or amount < 0 or amount > 1000000 then return end
    return {code,src,code >= 3 and first or 0,math.floor(amount)}
end

local function form(index)
    if index == 0 then return 1 end
    local _, name, active = GetShapeshiftFormInfo(index)
    if not active or not name then return 0 end
    if name == GetSpellInfo(5487) or name == GetSpellInfo(9634) then return 2 end
    if name == GetSpellInfo(768) then return 3 end
    return 4
end

local function controls()
    local root, stun = false, false
    for i=1,40 do
        local name, _, _, _, _, _, _, _, _, _, id = UnitDebuff("player",i)
        if not name then break end
        local flags = addon.Control[id]
        root = root or flags == 1 or flags == 3
        stun = stun or flags == 2 or flags == 3
    end
    return (root and 1 or 0) + (stun and 2 or 0) + (HasFullControl() and 0 or 4)
end

local function roots()
    local label = GetSpellInfo(339)
    if not label then return 0 end
    local rake, rip, moon = GetSpellInfo(1822), GetSpellInfo(1079), GetSpellInfo(8921)
    local damaging = false
    for i=1,40 do
        local name, _, _, _, _, _, finish, caster = UnitDebuff("target",i)
        if not name then break end
        if name == rake or name == rip or name == moon then damaging = true end
        if name == label then
            if not caster or not finish or finish <= 0 then return 0 end
            if caster == "player" then
                return 1+math.min(60000,math.max(0,math.floor(1000*(finish-GetTime()))))
            end
        end
    end
    return 1, damaging
end

local function pressure(row)
    local ms = row[2]
    if not last or last[5] == 0 or ms-last[2] > 250 or row[5] == 0 then
        losses = {}
    elseif last[3] > row[3] then
        losses[#losses+1] = {ms,last[3]-row[3]}
    end
    last = row
    while losses[1] and ms-losses[1][1] > 3000 do table.remove(losses,1) end
    local total = 0
    for _, drop in ipairs(losses) do total = total + drop[2] end
    return math.min(100,total)
end

function Defense.Observe(row, incoming)
    local ms = row[2]
    if row[7] > 0 then row[47] = serial(UnitGUID("target")) end
    if row[6] == 1 or (row[5] == 0 and last and last[5] == 1) then
        attackers, lastHit, lastStomp, lastRoots = {}, nil, nil, nil
    end
    if incoming then
        local code, guid = incoming[1], incoming[2]
        row[34], row[37], row[38], row[41] = code, incoming[3] or 0, incoming[4] or 0, incoming[5] or 0
        if guid then
            row[35], row[36] = serial(guid), Defense.Entry(guid)
            if code == 12 then attackers[guid] = nil
            elseif code ~= 9 then attackers[guid] = ms end
            if code <= 2 then lastHit = ms end
        end
    end
    local count = 0
    for guid, at in pairs(attackers) do
        if ms-at > 6000 then attackers[guid] = nil else count = count+1 end
    end
    if row[12] == 20549 then lastStomp = ms end
    if row[12] == 339 or row[12] == 1062 or row[12] == 5195 then lastRoots = ms end
    row[39], row[40] = math.min(255,count), controls()
    local damaging
    if row[7]>0 then row[44], damaging = roots() end
    row[45], row[46] = pressure(row), form(row[15])
    return damaging
end

local function ownHot(id)
    local label = GetSpellInfo(id)
    for i=1,40 do
        local name, _, _, _, _, _, _, caster = UnitBuff("player",i)
        if not name then break end
        if name == label and (not caster or caster == "player") then return true end
    end
    return false
end

local function ready(slots, available, ranks)
    for _, spell in ipairs(ranks) do
        if slots[spell] then
            if available(spell,0,0,true) then return spell end
            return
        end
    end
end

local growth = {8940,8939,8938,8936}
local hot = {2091,2090,1430,1058,774}
local entangle = {5195,1062,339}

local function learned(slots, ranks)
    for _, spell in ipairs(ranks) do
        if slots[spell] then return true end
    end
end

-- Return a suggestion only. No action bindings or navigation API. "Disengage"
-- is a tactical goal, not proof of a safe route or an order to run blindly.
function Defense.Choose(row, slots, available, melee, damaging)
    local ms, hp, mana, role, enemies = row[2],row[3],row[4],row[46],row[39]
    if row[5] == 0 or enemies == 0 or hp == 0 or row[6] == 1 or role == 0 or row[40] >= 2
        or row[17] == 1 or row[18] == 1 or UnitCastingInfo("player") or UnitChannelInfo("player") then return end
    local trapped = row[40] == 1
    local controlled = row[44] > 1
    local many = enemies >= 2
    -- Forecast one loss window with mana in reserve, two when nearly depleted.
    local lost = row[45]
    if many and not trapped and hp <= 2*lost and (mana < 20 or hp <= lost) then return 7,0 end
    local pressed = many or row[45] >= 15
    local emergency = hp <= 60 or pressed and hp <= 70
    local moving = GetUnitSpeed("player")
    local stop = moving == 0
    local range = melee()
    local near = lastHit and ms-lastHit < 2200 and (range == 1 or
        (range == nil and ms-lastHit < 700 and attackers[UnitGUID("target")] and CheckInteractDistance("target",3)))
    local stunned = lastStomp and ms-lastStomp < 2000

    if controlled and not trapped then
        if hp < 35 and not near then return 7,0 end
        if many and not emergency then return 8,0 end
    end
    if role == 1 then
        if emergency and near and stop and not stunned and ready(slots,available,{20549}) then return 3,20549 end
        local regrowth = ready(slots,available,growth)
        local renew = ready(slots,available,hot)
        local healing = ownHot(8936)
        local refreshed = ownHot(774)
        if emergency and stop and not healing and regrowth and (not near or stunned or hp>40) then return 4,regrowth end
        if hp < 80 and not refreshed and renew and (emergency or healing) then return 5,renew end
        if not emergency and many and not trapped and not near and not damaging and stop and row[44] == 1 and row[7] > 0
            and row[9] == 0 and row[8] > 0 and UnitIsVisible("target") and UnitCanAttack("player","target")
            and attackers[UnitGUID("target")] and IsOutdoors() and mana >= 45 and (not lastRoots or ms-lastRoots>2500) then
            local spell = ready(slots,available,entangle)
            if spell and IsSpellInRange(slots[spell],"spell","target")==1 then return 6,spell end
        end
    elseif emergency and mana >= 45 and (stop or not near)
            and ((stop and learned(slots,growth) and not ownHot(8936)) or (learned(slots,hot) and not ownHot(774))) then
        return 2,0
    end
    if role ~= 2 and mana >= 25 and (pressed or trapped) and ready(slots,available,{5487}) then return 1,5487 end
    if not trapped and moving and moving>0 and not near and hp < 45 then return 7,0 end
end

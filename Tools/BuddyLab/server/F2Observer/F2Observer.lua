-- Local manual session only. The account-wide log contains numeric CSV rows.
local _, addon = ...
local Feral, Defense = addon.Feral, addon.Defense
local limit = 72000
local frame = CreateFrame("Frame", nil, UIParent)
local badge = frame:CreateFontString(nil, "OVERLAY", "GameFontNormalSmall")
badge:SetPoint("TOP", UIParent, "TOP", 0, -8)
badge:Hide()

local function status(message, green)
    badge:SetText(message)
    badge:SetTextColor(green and .3 or 1, green and 1 or .45, .25)
    badge:Show()
end

local function eligible()
    local _, build = GetBuildInfo()
    local _, class = UnitClass("player")
    local _, race = UnitRace("player")
    local level = UnitLevel("player") or 0
    return tonumber(build) == 12340 and (GetRealmName() or ""):match("^%s*BuddyLab Local%s*$")
        and class == "DRUID" and race == "Tauren" and level >= 23 and level <= 80
end

-- 3.3.5a delivers the cast attempt number after the localized name and rank.
-- Only an unambiguous name/rank pair can resolve to one of these DBC entries.
local spellIDs = {
    5176,5177,5178,5179,5180,5185,5186,5187,5188,5189,774,1058,1430,2090,2091,
    339,1062,5195,8921,8924,8925,8926,8927,1126,5232,6756,5234,467,782,1075,20549,
    5487,768,783,1066,6807,6808,6809,779,780,99,1735,6795,5211,6798,5209,5221,
    1822,1079,9492,5215,1082,3029,1850,16979,8998,2637,2908,16857,770,8936,
    8938,8939,8940,5229,5217
}
local book = {}
local function loadBook()
    book = {}
    for _, id in ipairs(spellIDs) do
        local name, rank = GetSpellInfo(id)
        if name and name ~= "" then
            local ranks = book[name] or {}
            rank = rank or ""
            ranks[rank] = ranks[rank] and 0 or id
            book[name] = ranks
        end
    end
end

local function flag(value) return value and 1 or 0 end
local function visible(window) return flag(window and window:IsVisible()) end
local function percent(value, maximum)
    return math.min(100, math.max(0, math.floor(100 * value / maximum + .5)))
end

local function freeSlots()
    local total = 0
    for bag = 0, 4 do
        local slots, family = GetContainerNumFreeSlots(bag)
        if family == 0 then total = total + slots end
    end
    return total
end

local active, started, seq, lastMs, sinceSample, serial, lastTarget
local function target()
    local guid = UnitGUID("target")
    if guid ~= lastTarget then
        serial = serial + 1
        lastTarget = guid
    end
    -- HighGuid::Unit is F130. The following 24 bits are the creature template.
    local entry = Defense.Entry(guid)
    if entry then
        local maximum = UnitHealthMax("target")
        if entry and entry > 0 and maximum and maximum > 0 then
            return entry, percent(UnitHealth("target"), maximum), flag(UnitIsDead("target"))
        end
    end
    return 0, 0, 0
end

-- The comparison is frozen on a periodic sample, before any cast event.
-- Build 12340 indexes the spellbook by slot and can reorder shapeshift forms.
local slots
local function learned()
    local known = {}
    for tab = 1, GetNumSpellTabs() do
        local _, _, offset, count = GetSpellTabInfo(tab)
        for i = offset + 1, offset + count do
            local name, rank = GetSpellName(i, "spell")
            local ranks = book[name]
            local id = ranks and ranks[rank or ""]
            if id and id ~= 0 then known[id] = i end
        end
    end
    return known
end

local function available(id, energy, cost, self)
    local slot = slots[id]
    if not slot or energy < cost then return false end
    local name, rank = GetSpellName(slot, "spell")
    if not book[name] or book[name][rank or ""] ~= id then return false end
    local start, duration, enabled = GetSpellCooldown(slot, "spell")
    local usable, short = IsUsableSpell(slot, "spell")
    return start == 0 and duration == 0 and enabled == 1 and usable and not short
        and (self or IsSpellInRange(slot, "spell", "target") == 1)
end

local function melee()
    slots = slots or learned()
    local slot = slots[3029] or slots[1082] or slots[1822]
    if slot then return IsSpellInRange(slot, "spell", "target") end
end

local function suggest(row, damaging)
    slots = slots or learned()
    local action, spell = Defense.Choose(row,slots,available,melee,damaging)
    if action then
        row[42],row[43] = action,spell
        return 0
    end
    if row[44]>1 or row[40]~=0 or row[39]>=2 then return 0 end
    if row[3] == 0 or row[6] ~= 0 or row[7] == 0 or row[8] == 0 or row[9] ~= 0
        or row[16] == 0 or row[17] ~= 0 or row[18] ~= 0 then return 0 end
    if not UnitCanAttack("player", "target") or not UnitIsVisible("target") or not HasFullControl()
        or UnitCastingInfo("player") or UnitChannelInfo("player") then return 0 end
    if row[15] ~= 0 then return Feral.Choose(row, slots, available) end
    if row[5] == 0 then
        if row[3] < 85 then return 1 end
        if row[4] < 75 then return 2 end
        if row[10] <= 1 then return 3 end
    end
    return 0
end

local function stop()
    active, lastTarget = false, nil
    Feral.Reset()
    Defense.Reset()
    badge:Hide()
end

local function sample(kind, startID, successID, failedID, periodic, fact, incoming)
    if not active then return end
    if not eligible() then stop() return end
    local hp, mp = UnitHealthMax("player"), UnitPowerMax("player", 0)
    local ms = kind == 1 and 0 or math.floor((GetTime() - started) * 1000 + .5)
    if not hp or hp <= 0 or not mp or mp <= 0 or ms < lastMs then
        stop()
        status("F2 OFF")
        return
    end
    local full = #F2ObserverDB >= limit - 1 or ms >= 86400000
    if full then kind, startID, successID, failedID = 2, nil, nil, nil end
    local entry, health, dead = target()
    seq, lastMs = seq + 1, math.min(ms, 86400000)
    local row = {
        seq, lastMs, percent(UnitHealth("player"), hp), percent(UnitPower("player", 0), mp),
        flag(UnitAffectingCombat("player")), flag(UnitIsDeadOrGhost("player")),
        entry, health, dead, freeSlots(), startID or 0, successID or 0, failedID or 0,
        UnitLevel("player"), GetShapeshiftForm(), visible(TargetFrame),
        visible(CastingBarFrame), visible(LootFrame), kind, serial, 0
    }
    for i = 22, 47 do row[i] = 0 end
    if fact and kind == 0 and entry > 0 then
        row[28], row[29], row[30] = fact[1], fact[2], fact[3]
    end
    local ready = pcall(Feral.Observe, row, melee)
    local defense, damaging = pcall(Defense.Observe, row, kind==0 and incoming)
    if ready and defense and periodic and kind == 0 then
        local ok, choice, reason = pcall(suggest, row, damaging)
        if ok then row[21], row[31] = choice, reason or 0 end
    end
    F2ObserverDB[#F2ObserverDB + 1] = table.concat(row, ",")
    if kind == 2 then stop() end
    if full then status("F2 FULL") end
end

local function enter()
    stop()
    if not eligible() then return end
    if F2ObserverDB == nil then F2ObserverDB = {} end
    if type(F2ObserverDB) ~= "table" then status("F2 OFF") return end
    if #F2ObserverDB >= limit - 1 then status("F2 FULL") return end
    slots = nil
    loadBook()
    active, started, seq, lastMs, sinceSample, serial = true, GetTime(), 0, 0, 0, 0
    status("F2 REC", true)
    sample(1)
end

local casts = {
    UNIT_SPELLCAST_START = 1, UNIT_SPELLCAST_SUCCEEDED = 2,
    UNIT_SPELLCAST_FAILED = 3, UNIT_SPELLCAST_INTERRUPTED = 3
}
for event in pairs(casts) do frame:RegisterEvent(event) end
for _, event in ipairs({
    "PLAYER_ENTERING_WORLD", "PLAYER_LEAVING_WORLD", "PLAYER_LOGOUT",
    "PLAYER_TARGET_CHANGED", "PLAYER_REGEN_DISABLED", "PLAYER_REGEN_ENABLED",
    "PLAYER_DEAD", "PLAYER_ALIVE", "PLAYER_UNGHOST", "UPDATE_SHAPESHIFT_FORM",
    "LOOT_OPENED", "LOOT_CLOSED", "SPELLS_CHANGED", "COMBAT_LOG_EVENT_UNFILTERED"
}) do frame:RegisterEvent(event) end

frame:SetScript("OnEvent", function(_, event, unit, name, rank, ...)
    if event == "PLAYER_ENTERING_WORLD" then enter() return end
    if not active then return end
    if event == "PLAYER_LEAVING_WORLD" or event == "PLAYER_LOGOUT" then sample(2) return end
    if event == "SPELLS_CHANGED" then slots = nil return end
    if event == "COMBAT_LOG_EVENT_UNFILTERED" then
        local fact = Feral.Fact(unit, name, rank, ...)
        local incoming = Defense.Log(unit,name,rank,...)
        if fact or incoming then sample(0, nil, nil, nil, false, fact,incoming) end
        return
    end
    local channel = casts[event]
    if not channel then sample(0) return end
    if unit ~= "player" then return end
    local id = book[name] and book[name][rank or ""] or 0
    local failed = channel == 3 and {11,nil,id,0,event=="UNIT_SPELLCAST_INTERRUPTED" and 2 or 1}
    sample(0, channel == 1 and id, channel == 2 and id, channel == 3 and id,nil,nil,failed)
end)

frame:SetScript("OnUpdate", function(_, dt)
    if not active then return end
    sinceSample = sinceSample + dt
    if sinceSample >= .1 then
        sinceSample = sinceSample % .1
        sample(0, nil, nil, nil, true)
    end
end)

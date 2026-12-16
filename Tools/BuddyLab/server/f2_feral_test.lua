-- Run from BuddyLab under Lua 5.1. No client, server, chat or source identifiers.
local ns, hooks = {}, {}
local noop=function() end
local now, target, hp, hero, speed, moving, inMelee, energy, combo, rake, rip = 0, "0xF130000CBB000001",1000,100,0,0,true,100,0,0,0
local combat=true
local cat=true
local player="0x0000000000000001"
local spellIDs={768,1082,1079,1822,5221,5179}
function CreateFrame()
 return {CreateFontString=function() return {SetPoint=noop,Hide=noop,Show=noop,SetText=noop,SetTextColor=noop} end, RegisterEvent=noop,SetScript=function(_,k,f) hooks[k]=f end}
end
function GetBuildInfo() return "3.3.5a",12340 end
function UnitClass() return "", "DRUID" end
function UnitRace() return "", "Tauren" end
function GetRealmName() return "BuddyLab Local" end
function UnitLevel() return 24 end
function UnitGUID(unit) if unit=="player" then return player else return target end end
function UnitHealthMax(unit) if unit=="player" then return 100 else return 1000 end end
function UnitHealth(unit) if unit=="player" then return hero else return hp end end
function UnitPowerMax() return 100 end
function UnitPower(unit,kind) if kind==3 then return energy else return 100 end end
function GetTime() return now end
function GetContainerNumFreeSlots() return 2,0 end
function GetShapeshiftForm() return cat and 3 or 0 end
function GetShapeshiftFormInfo() return "","Spell768",true end
function GetSpellInfo(id) return "Spell"..id,"" end
function GetNumSpellTabs() return 1 end
function GetSpellTabInfo() return nil,nil,0,#spellIDs end
function GetSpellName(i) return GetSpellInfo(spellIDs[i]) end
function UnitPowerType() return cat and 3 or 0 end
function UnitClassification() return "normal" end
function GetComboPoints() return combo end
function UnitDebuff(unit,i)
 local id,expiry
 if i==1 and rake>now then id,expiry=1822,rake
 elseif (i==1 and rake<=now or i==2 and rake>now) and rip>now then id,expiry=1079,rip
 else return nil end
 return "Spell"..id,"","",1,"",9,expiry,"player"
end
local function yes()return true end
TargetFrame={IsVisible=yes}
UnitIsUnit=yes;UnitIsVisible=yes;UnitCanAttack=yes;HasFullControl=yes;UnitCastingInfo=noop;UnitChannelInfo=noop
function UnitIsDeadOrGhost() return false end
function UnitIsDead() return hp<=0 end
function UnitAffectingCombat() return combat end
function IsUsableSpell() return true,false end
function GetSpellCooldown() return 0,0,1 end
function IsSpellInRange() return inMelee and 1 or 0 end
function CheckInteractDistance()return inMelee end
function GetUnitSpeed(u) if u=="player" then return moving else return speed end end
function UnitAttackSpeed() return 1 end
function IsCurrentSpell() return true end
for _,source in ipairs({"Feral.lua","F2Observer.lua"}) do
    assert(loadfile("server/F2Observer/"..source))("F2Observer",ns)
end
local function event(...) hooks.OnEvent(nil,...) end
local function last() local row={} for v in string.gmatch(F2ObserverDB[#F2ObserverDB],"%d+") do row[#row+1]=tonumber(v) end return row end
local function advance(h)
 now=now+.101;hp=h;hooks.OnUpdate(nil,.101);return last()
end
local function combatlog(k,spell,amount,source,to)
 now=now+.01
 event("COMBAT_LOG_EVENT_UNFILTERED",now,k,source or player,"name",0,to or target,"npc",0,spell,"spell",1,amount)
end
local function fresh(h)
 event("PLAYER_LEAVING_WORLD")
 now=now+1;hp=h or 1000;hero=100;combo=0;energy=100;speed=0;moving=0;inMelee=true;rake=0;rip=0
 event("PLAYER_ENTERING_WORLD")
end
fresh()
for i=1,10 do advance(1000-i*62) end
assert(last()[21]==1082,"short life at 38 pct requires direct hit")

local function expected(spell,why,where)
 local r=last(); assert(#r==33 and r[21]==spell and r[31]==why,where..": expected "..spell.."/"..why..", got "..r[21].."/"..r[31])
end
local function success(id)
 now=now+.05;event("UNIT_SPELLCAST_SUCCEEDED","player","Spell"..id,"")
end
expected(1082,1,"38pct quick")
success(1082)
combatlog('SPELL_DAMAGE',1082,180)
assert(last()[28]==3 and last()[29]==1082 and last()[30]==180)
advance(200)
success(1082)
combatlog('SPELL_DAMAGE',1082,200)
advance(0)
fresh()
for i=1,10 do advance(1000-i*10) end
expected(1822,2,"slow target")
success(1822)
advance(895)
expected(1082,1,"pending rake")
combatlog('SPELL_MISSED',1822,"MISS")
assert(last()[28]==4 and last()[29]==1822 and last()[30]==0)
advance(891)
expected(1822,2,"miss allows retry after cooldown")
rake=now+8;advance(890);expected(1082,1,"active rake")
combo=4;advance(885);expected(1079,3,"long bleed")
success(1079);advance(880);expected(1082,1,"pending rip")
rip=now+12;advance(878);expected(1082,1,"active rip")
combatlog("SPELL_PERIODIC_DAMAGE",1079,37)
assert(last()[28]==5 and last()[30]==37)
combatlog("SPELL_PERIODIC_MISSED",1079,"DODGE")
assert(last()[28]==6 and last()[30]==0)
local prior=#F2ObserverDB
combatlog("SPELL_DAMAGE",5179,36)
combatlog("SPELL_DAMAGE",1822,34,"other",target)
combatlog("SPELL_DAMAGE",1822,34,player,"other")
assert(#F2ObserverDB==prior)
fresh(1000);advance(380);expected(0,0,"single critical hit does not prove target life")
fresh(310);advance(310);expected(0,0,"static below 35%")
speed=5;moving=3;inMelee=false;advance(305)
assert(last()[33]~=1)
moving=0;inMelee=true;advance(301)
inMelee=false;advance(297);assert(last()[33]==1)
assert(last()[21]==0)
inMelee=true;advance(285);expected(1822,5,"catching fleeing npc")
success(1822);rake=now+8;combo=2;advance(250);expected(1079,6,"fleeing add rip")
success(1079);rip=now+10;advance(205);expected(1082,1,"do not overwrite")
local original = target
target=nil;advance(0)
target=original;speed=0;rake=0;rip=0;combo=0
advance(330);assert(last()[33]==2,"reselecting the same creature cannot corroborate risk")
expected(0,0,"same creature after a selection gap")
target='0xF130000CBB000002'
advance(340);assert(last()[33]==3);expected(1822,5,"same NPC entry previously observed")
target='0xF130000CBA000003';advance(330);assert(last()[33]==2);expected(0,0,"do not transfer")
speed=5;inMelee=false;now=now+.45;advance(320)
assert(last()[33]==2)
fresh(300);energy=50
combatlog('SWING_DAMAGE',54)
for i=1,9 do advance(246) end
combatlog('SWING_DAMAGE',46)
for i=1,7 do advance(42) end
expected(0,4,"pending lethal swing")
combatlog('SWING_MISSED',"MISS")
assert(last()[28]==2 and last()[30]==0)
advance(41);expected(1082,1,"swing missed")
hero=45;advance(40);expected(0,0,"unsafe hp")
hero=95;energy=15;advance(35);expected(0,0,"no energy")
fresh(800)
combatlog("SPELL_DAMAGE",1082,150)
combatlog("SPELL_DAMAGE",1822,18)
combatlog("SPELL_PERIODIC_DAMAGE",1822,12)
for i=1,10 do advance(800-i*12) end
expected(1082,1,"one tick and impact trail direct hit")
fresh(800)
combatlog("SPELL_DAMAGE",1082,65)
combatlog("SPELL_DAMAGE",1822,38)
combatlog("SPELL_PERIODIC_DAMAGE",1822,45)
for i=1,10 do advance(800-i*12) end
expected(1822,2,"one tick and impact beat direct hit")
fresh(800)
combatlog("SPELL_DAMAGE",1082,65)
combatlog("SPELL_DAMAGE",1822,38)
combatlog("SPELL_PERIODIC_DAMAGE",1822,45)
for i=1,10 do advance(800-i*40) end
expected(1082,1,"ignore ticks beyond expected life")
fresh(300)
speed=4;advance(290);inMelee=false;advance(285);inMelee=true;advance(281)
local r=last()
local function choose(deadline)
 return ns.Feral.Choose(r,{[1082]=1,[1822]=2},function()return true end, deadline)
end
assert(choose(2800)==1082,"no periodic damage before help")
assert(choose(3150)==1822,"allow tick before help")
combatlog("SPELL_PERIODIC_DAMAGE",1822,90)
rake=now+6;advance(60)
r=last();assert(choose(3150)==0,"active bleed should be lethal before help")
assert(choose(2600)==1082,"active bleed too late")
assert(choose(nil)==1082,"do not assume help")
-- The enemy is still moving away. Even a tick due now should not suppress a lethal hit.
combo=4;energy=50
combatlog("SPELL_DAMAGE",1082,72)
rake=now+.25
advance(60);expected(1082,1,"known direct kill while fleeing and no help estimate")
fresh(900)
energy=55
combatlog("SPELL_DAMAGE",1082,75)
combatlog("SPELL_PERIODIC_DAMAGE",1822,76)
rake=now+3
for i=1,26 do advance(72) end
expected(1082,1,"tick still over 350 ms away")
advance(72);expected(0,4,"lethal bleed due without flight")
combatlog("SPELL_PERIODIC_MISSED",1822,"IMMUNE")
advance(72);expected(1082,1,"miss invalidates the old tick estimate")
fresh(900)
energy=55
combatlog("SPELL_DAMAGE",1082,75)
combatlog("SPELL_PERIODIC_DAMAGE",1822,23)
combatlog("SPELL_PERIODIC_DAMAGE",1079,32)
rake=now+2.95;rip=now+3.02
for i=1,26 do advance(55) end
expected(1082,1,"one tick alone is insufficient")
advance(55);expected(0,4,"two imminent periodic effects combine")
fresh(900)
energy=55
combatlog("SPELL_DAMAGE",1082,75)
combatlog("SPELL_PERIODIC_DAMAGE",1822,23)
rake=now+3
combatlog("SWING_DAMAGE",37)
for i=1,10 do advance(58) end
combatlog("SWING_DAMAGE",32)
for i=1,10 do advance(58) end
combatlog("SWING_DAMAGE",35)
for i=1,6 do advance(55) end
expected(1082,1,"swing and tick not yet due")
advance(55);expected(0,4,"swing plus bleed combine")
fresh(1000)
for i=1,10 do advance(1000-i*10) end
combatlog("SPELL_MISSED",1822,"MISS")
success(1822);advance(890)
expected(1822,2,"miss received immediately before cast success")
local l=ns.Feral.LethalBefore
local active={{next=2000,remains=6000,period=2000,amount=25},{next=3000,remains=3000,period=3000,amount=5}}
assert(l(60,4000,5,active)==4000)
assert(not l(60,3999,5,active))
assert(not l(60,nil,5,active))
assert(l(5,1,5,active)==0)
event("PLAYER_LEAVING_WORLD")
for _,v in ipairs(F2ObserverDB) do assert(v:match("^[0-9,]+$") and not v:find(original,1,true)) end
if not arg or arg[1] ~= "--fixture" then return end
local out=assert(io.open("builds/feral-f2.lua","wb"))
out:write("F2ObserverDB = {\n")
for i,v in ipairs(F2ObserverDB) do out:write("\t\"",v,"\", -- [",i,"]\n") end
out:write("}\n")
out:close()

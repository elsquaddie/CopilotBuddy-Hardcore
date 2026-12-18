-- Run from BuddyLab under Lua 5.1. No client, server, chat or source identifiers.
-- First, in local lab WSL: python3 -B server/f2_control.py > builds/f21-ctl-fixture.lua
local ns, hooks = {}, {}
local noop=function() end
local now, target, hp, hero, speed, moving, inMelee, energy, combo, rake, rip = 0, "0xF130000CBB000001",1000,100,0,0,true,100,0,0,0
local combat=true
local cat=true
local player="0x0000000000000001"
local spellIDs={768,1082,1079,1822,5221,5179,5487,20549,8939,2090,1062}
local bear, mana, controls, rootEnd, regrowth, rejuvenation=false,100,{},0,0,0
local disabled,full={},true
SPELL_FAILED_MOVING="moving"
SPELL_FAILED_NOT_READY="not ready"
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
function UnitPower(unit,kind) if kind==3 then return energy else return mana end end
function GetTime() return now end
function GetContainerNumFreeSlots() return 2,0 end
function GetShapeshiftForm() return bear and 1 or cat and 3 or 0 end
function GetShapeshiftFormInfo() return "",bear and "Spell5487" or "Spell768",true end
function GetSpellInfo(id) return "Spell"..id,"" end
function GetNumSpellTabs() return 1 end
function GetSpellTabInfo() return nil,nil,0,#spellIDs end
function GetSpellName(i) return GetSpellInfo(spellIDs[i]) end
function UnitPowerType() return bear and 1 or cat and 3 or 0 end
function UnitClassification() return "normal" end
function GetComboPoints() return combo end
function UnitDebuff(unit,i)
 if unit=="player" then
  if controls[i] then return "hostile","","",1,"",5,now+2,nil,false,false,controls[i] end
  return nil
 end
 if rootEnd>now and i==1 then return "Spell339","","",1,"",8,rootEnd,"player",false,false,1062 end
 local id,expiry
 if i==1 and rake>now then id,expiry=1822,rake
 elseif (i==1 and rake<=now or i==2 and rake>now) and rip>now then id,expiry=1079,rip
 else return nil end
 return "Spell"..id,"","",1,"",9,expiry,"player"
end
function UnitBuff(unit,i)
 if i==1 and regrowth>now then return "Spell8936","","",1,"",21,regrowth,"player",false,false,8939 end
 if (i==1 and regrowth<=now or i==2 and regrowth>now) and rejuvenation>now then
  return "Spell774","","",1,"",12,rejuvenation,"player",false,false,2090 end
end
local function yes()return true end
TargetFrame={IsVisible=yes}
UnitIsUnit=yes;UnitIsVisible=yes;UnitCanAttack=yes;UnitCastingInfo=noop;UnitChannelInfo=noop
function HasFullControl() return full end
IsOutdoors=yes
function UnitIsDeadOrGhost() return false end
function UnitIsDead() return hp<=0 end
function UnitAffectingCombat() return combat end
function IsUsableSpell() return true,false end
function GetSpellCooldown(i) if disabled[spellIDs[i]] then return 1,30,1 end return 0,0,1 end
function IsSpellInRange(i) return (spellIDs[i]==1062 or inMelee) and 1 or 0 end
function CheckInteractDistance()return inMelee end
function GetUnitSpeed(u) if u=="player" then return moving else return speed end end
function UnitAttackSpeed() return 1 end
function IsCurrentSpell() return true end
assert(loadfile("builds/f21-ctl-fixture.lua"))("F2Observer",ns)
for _,source in ipairs({"Feral.lua","Defense.lua","F2Observer.lua"}) do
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
 local r=last(); assert(#r==47 and r[21]==spell and r[31]==why,where..": expected "..spell.."/"..why..", got "..r[21].."/"..r[31])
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
-- Two points are useful only if the second tick can land or an enemy is leaving.
fresh(800);combo=2;rake=now+7
for i=1,10 do advance(800-i*12) end
expected(1079,3,"two points, two ticks, Rake active")
fresh(800);combo=2;rake=now+7
for i=1,10 do advance(800-i*22) end
expected(1082,1,"no second tick")
fresh(800);combo=2;rake=now+7
combatlog("SPELL_DAMAGE",1082,130)
for i=1,10 do advance(800-i*12) end
expected(1082,1,"prefer known strike to unmeasured short Rip")
fresh(400);combo=2
speed=5;advance(390);inMelee=false;advance(350);inMelee=true;advance(330)
expected(1079,6,"earlier first tick against fleeing target")

local spider="0xF130000EEB000001"
local second="0xF130000EEB000002"
local hunter="0xF130000F56000003"
local function incoming(src,k,id,value)
 combatlog(k,id,value,src,player)
 return last()
end
local function advice(code,spell)
 local row=advance(hp)
 assert(row[42]==code and row[43]==spell,"defense expected "..code.."/"..spell..", got "..row[42].."/"..row[43])
 if code>0 then assert(row[21]==0 and row[31]==0) end
 return row
end
target=spider;cat=false;fresh()
local at=incoming(spider,"SWING_DAMAGE",32)
assert(at[34]==1 and at[35]==at[47] and at[36]==3819 and at[38]==32 and at[39]==1)
at=incoming(second,"SWING_MISSED","DODGE")
assert(at[34]==2 and at[35]~=at[47] and at[36]==3819 and at[39]==2)
assert(advice(1,5487)[46]==1)
controls={12023};at=incoming(spider,"SPELL_AURA_APPLIED",12023,"DEBUFF")
assert(at[34]==8 and at[37]==12023 and at[40]==1)
advice(1,5487)
bear=true;hero=83;assert(advice(0,0)[46]==2)
-- The opening hit in this sustained fight is outside the final three seconds.
for i=1,30 do advance(hp) end
incoming(spider,"SWING_DAMAGE",24)
hero=59;advice(2,0)
controls={12023,5211};full=false;assert(advice(0,0)[40]==7)
controls={};full=true;bear=false
assert(incoming(spider,"SPELL_AURA_REMOVED",12023,"DEBUFF")[34]==9)
hero=51;advice(3,20549)
event("UNIT_SPELLCAST_FAILED","player","Spell20549","")
assert(last()[13]==20549 and last()[34]==11 and last()[41]==1)
combatlog("SPELL_CAST_FAILED",20549,"not ready")
assert(last()[41]==6)
combatlog("SPELL_CAST_FAILED",8939,"moving")
assert(last()[41]==3)
combatlog("SPELL_CAST_FAILED",8939,"not logged details")
assert(last()[41]==1)
event("UNIT_SPELLCAST_INTERRUPTED","player","Spell8939","")
assert(last()[41]==2)
hero=46;success(20549);disabled[20549]=true
hero=42;advice(4,8939)
hero=74;success(8939);regrowth=now+20;advice(5,2090)
hero=69;success(2090);rejuvenation=now+11;advice(1,5487)
assert(incoming(second,"SPELL_INTERRUPT",1766,8939)[34]==10)
assert(incoming(second,"SPELL_CAST_START",12023)[34]==6)
assert(incoming(second,"SPELL_CAST_SUCCESS",12023)[34]==7)
assert(incoming(hunter,"RANGE_DAMAGE",6660,34)[34]==3)
assert(incoming(hunter,"SPELL_MISSED",6660,"MISS")[34]==4)
assert(incoming(hunter,"SPELL_PERIODIC_DAMAGE",123,14)[34]==5)
assert(last()[39]==3)
combatlog("UNIT_DIED",nil,nil,nil,second)
assert(last()[34]==12 and last()[39]==2)
local n=#F2ObserverDB
incoming("0x0000000000000002","SWING_DAMAGE",44)
combatlog("UNIT_DIED",nil,nil,nil,"0xF130123456000008")
assert(n==#F2ObserverDB)
disabled={};regrowth=0;rejuvenation=0;fresh()
inMelee=false
incoming(spider,"SWING_DAMAGE",14)
incoming(second,"SPELL_DAMAGE",999,8)
rake=now+7;advice(1,5487)
rake=0;rip=now+6;advice(1,5487)
rip=0;moving=3;advice(1,5487)
moving=0;disabled[1062]=true;advice(1,5487)
disabled={}
mana=10;advice(0,0)
mana=100
advice(6,1062)
rootEnd=now+6;assert(advice(8,0)[44]>1)
hero=28;advice(7,0)
controls={122};assert(advance(hp)[42]~=7)
controls={};rootEnd=0;mana=10;inMelee=true;hero=90
assert(advice(7,0)[45]==72,"healing restores HP but does not erase incoming pressure")
now=now+6.1;assert(advance(hp)[39]==0)
cat=true;mana=100;fresh()
incoming(spider,"SWING_DAMAGE",4);incoming(second,"SWING_DAMAGE",6)
assert(advice(1,5487)[46]==3)
rootEnd=now+8;advice(8,0)
assert(last()[21]==0)
rootEnd=0
-- At low mana, two loss windows can exhaust HP. With reserves, require one.
fresh();mana=19;hero=67
incoming(spider,"SWING_DAMAGE",33);incoming(second,"SWING_MISSED","DODGE")
assert(advance(hp)[42]~=7)
hero=66;assert(advice(7,0)[46]==3)
mana=20;assert(advance(hp)[42]~=7)
bear=true;cat=false;mana=100
hero=51;advice(2,0)
hero=50;assert(advice(7,0)[46]==2)
controls={12023};assert(advance(hp)[42]~=7)
controls={5211};advice(0,0)
controls={};full=false;advice(0,0)
full=true;bear=false;advice(7,0)
now=now+.3;hero=30;mana=10
at=advance(hp)
assert(at[39]==2 and at[45]==0 and at[42]~=7,"a gap invalidates the loss window")
fresh();incoming(spider,"SWING_DAMAGE",60);hero=40
assert(advance(hp)[42]~=7,"a single attacker is not a group")
event("PLAYER_LEAVING_WORLD")
for _,v in ipairs(F2ObserverDB) do assert(v:match("^[0-9,]+$") and not v:find(original,1,true)) end
if not arg or arg[1] ~= "--fixture" then return end
local out=assert(io.open("builds/f21-fixture.lua","wb"))
out:write("F2ObserverDB = {\n")
for i,v in ipairs(F2ObserverDB) do out:write("\t\"",v,"\", -- [",i,"]\n") end
out:write("}\n")
out:close()

using System.Globalization;
using System.IO;
using Styx;
using Styx.Logic.Inventory.Frames.Gossip;
using Styx.Logic.Inventory.Frames.LootFrame;
using Styx.Logic.Inventory.Frames.Quest;
using Styx.Logic.Combat;
using Styx.Logic.Pathing;
using Styx.WoWInternals;
using Styx.WoWInternals.WoWObjects;

internal sealed class MissingHeartbeatException(string reason="Game heartbeat unavailable") : IOException(reason);

internal sealed class Observation
{
    private double nextSample,nextWorld,nextQuery,nextSkills,fastUntil;
    private int slowWorld;
    internal int Clock {get;private set;}
    internal bool FullScan {get;private set;}
    private int meat,feathers,belts,heads,slots;
    private int? bagUnits;
    private Dictionary<int,int>? itemCounts;
    private int[]? openStacks;
    private bool history,blocked,stompReady;
    private bool subscribed;
    private volatile bool historyConfirmed;
    private const string HistoryEvent="QUEST_QUERY_COMPLETE";
    private void OnHistory(object sender,LuaEventArgs args)=>historyConfirmed=true;
    private void EndHistory()
    {
        if(!subscribed) return;
        Lua.Events.DetachEvent(HistoryEvent,OnHistory);
        subscribed=false;
    }
    private bool watchingTrainer;
    private void OnTrainer(object sender,LuaEventArgs args)
    {
        Services.MenuChanged();
        Weapons.MenuChanged();
    }
    private void WatchTrainer(bool open)
    {
        if(open==watchingTrainer) return;
        if(open) Lua.Events.AttachEvent("TRAINER_CLOSED",OnTrainer);
        else Lua.Events.DetachEvent("TRAINER_CLOSED",OnTrainer);
        watchingTrainer=open;
    }
    public void Unsubscribe()
    {
        try {EndHistory();}
        finally {WatchTrainer(false);}
    }
    public readonly FieldTravel Transport=new();
    public readonly WeaponDesk Weapons=new();
    private LocalFrame? local;
    public bool CheckKitchen {get;set;}
    public bool CheckGuards {get;set;}
    public readonly Cooking Kitchen=new();
    internal readonly MedicineDesk Medicine=new();
    private readonly HashSet<int> rewards=[];
    private readonly Dictionary<int,Stage> phases=[];
    private readonly Dictionary<ulong,(double until,bool sight)> sight=[];
    private readonly Dictionary<ulong,(double until,bool hostile)> factions=[];
    private bool refreshedReaction;
    private double nextTrim;
    private bool Hostile(WoWUnit unit,double time)
    {
        // The reaction API needs a client round trip. Walking into a camp used to
        // expire all cached entries together. Renew one resident per frame, while
        // new arrivals and actual attackers still get a live check immediately.
        ulong id=unit.Guid;
        bool resident=factions.TryGetValue(id,out var cached);
        if(resident && (time<cached.until || refreshedReaction)) return cached.hostile;
        refreshedReaction=true;
        bool hostile=unit.IsHostile;
        factions[id]=(time+3+(id%101)*.013,hostile);
        return hostile;
    }
    private readonly Dictionary<int,WoWSpell> known=[];
    private int fishingSpell;
    internal static bool Rod(LocalPlayer me)=>me.Inventory?.Equipped?.MainHand?.ItemInfo is
        {ItemClass:WoWItemClass.Weapon,WeaponClass:WoWItemWeaponClass.FishingPole};
    private FishingState? Fishing(LocalPlayer me)
    {
        if(fishingSpell==0 || !Rod(me)) return null;
        var own=ObjectManager.GetObjectsOfType<WoWGameObject>(true,false)
            .FirstOrDefault(o=>o.IsValid && o.CanFish && o.CreatedByGuid==me.Guid && o.Distance<35);
        return new(fishingSpell,own?.Guid??0,own?.SubObj is WoWFishingBobber {IsBobbing:true},
            me.BagItems.Where(i=>i.IsValid).Sum(i=>(int)i.StackCount));
    }
    private Ability[] skills=[];
    private static readonly int[] SpellKeys=[5176,5185,8921,774,467,339,1126,8936,20549];
    private readonly Dictionary<int,int> cooldowns=[];
    private double sampled;
    private void ReadCooldowns(string? values,double time)
    {
        sampled=time;
        cooldowns.Clear();
        var parts=values?.Split(',');
        if(parts?.Length==SpellKeys.Length)
            for(int i=0;i<parts.Length;i++)
                if(int.TryParse(parts[i],out int ms) && ms>=0) cooldowns.Add(SpellKeys[i],ms);
        skills=skills.Select(WithCooldown).ToArray();
    }
    private Ability WithCooldown(Ability k)=>cooldowns.TryGetValue(k.Base,out int ms)
        ?k with {CooldownMs=ms,CooldownAt=sampled}:k with {CooldownMs=null,CooldownAt=null};
    private Objective[] objectives=[];
    private QuestPart[] work=[];
    private Resource[] resources=[];
    private Dialog ui=new();
    private int selectedOffer;
    private string menu="";
    private Dictionary<int,int> offers=[],turnIns=[];
    public bool SelectQuest(int id,bool turn,System.Action authorize)
    {
        if(ui.Pane!=Pane.Gossip || !(turn?turnIns:offers).TryGetValue(id,out int index)) return false;
        string method=ui.Greeting ? (turn?"SelectActiveQuest":"SelectAvailableQuest")
            : (turn?"SelectGossipActiveQuest":"SelectGossipAvailableQuest");
        authorize();
        Lua.DoString(method+"("+index+")");
        selectedOffer=turn?0:id;
        return true;
    }
    private JournalEntry[] journal=[];
    private Source[] sources=[];
    private readonly SourceReach reach=new();
    internal static WoWObject? InRange(Source source)
    {
        WoWObject? found=source.Object ? ObjectManager.GetObjectByGuid<WoWGameObject>(source.Id)
            : ObjectManager.GetObjectByGuid<WoWUnit>(source.Id);
        return found is {IsValid:true,WithinInteractRange:true} && found.Entry==source.Entry &&
            found is not WoWUnit {Dead:true}?found:null;
    }
    public readonly CampServices Services=new();
    private CampFrame? camp;
    public void RefreshSkills()=>nextSkills=0;
    private Minimap? radar;
    private Supplies? supplies;
    private readonly Equipment gear=new();
    private static readonly Lazy<HashSet<int>> caches=new(()=>Cooking.Data<HashSet<int>>("caches"));
    internal static bool Cache(int entry)=>caches.Value.Contains(entry);
    private double nextDrink;
    private int drink,food,groupMask=5;
    private static int Number(string text)=>int.TryParse(text,out var n)?n:0;
    public int[] Book {get;private set;}=[];
    public static Point At(WoWPoint p)=>new(p.X,p.Y,p.Z);
    public void Refresh(double now,bool reward=false)
    {
        fastUntil=now+2;
        nextSample=nextWorld=0;
        if(reward) {nextQuery=now+.4;gear.Invalidate();}
        nextDrink=0;
    }

    // One game-thread request for the slow-changing data. GetTime is a client heartbeat:
    // a sequence number from the adapter alone cannot prove that the game is advancing.
    // This client SDK measures scripts in characters but transmits UTF-8 bytes.
    // Escape non-ASCII literals to keep both lengths identical on localized clients.
    private static readonly string ReadUi=string.Concat(System.Text.Encoding.UTF8.GetBytes(BindSpells(Query).Replace("#waterCount#",WaterPack.CountLua).Replace("#medicine#",MedicineDesk.Scan))
        .Select(b=>b<128?((char)b).ToString():"\\"+b.ToString("D3",CultureInfo.InvariantCulture)));
    private static string BindSpells(string body)=>body.Replace("#spells#",string.Join(",",SpellKeys));
    private const string InterfaceState="""
        local function spellClocks()
            local values={}
            for _,key in ipairs({#spells#}) do
                local name=GetSpellInfo(key)
                local ms=-1
                if name then
                    local start,duration,enabled=GetSpellCooldown(name)
                    if start and duration and enabled==1 then
                        ms=math.max(0,math.ceil((start+duration-GetTime())*1000))
                    end
                end
                table.insert(values,ms)
            end
            return table.concat(values,',')
        end
        local pane=0
        if LootFrame and LootFrame:IsVisible() then pane=1
        elseif QuestFrame and QuestFrame:IsVisible() then
            if QuestFrameAcceptButton:IsVisible() then pane=2
            elseif QuestFrameCompleteButton:IsVisible() then pane=3
            elseif QuestFrameCompleteQuestButton:IsVisible() then pane=4
            elseif QuestFrameGreetingPanel and QuestFrameGreetingPanel:IsVisible() then pane=5
            else pane=6 end
        elseif GossipFrame and GossipFrame:IsVisible() then pane=7
        elseif MerchantFrame and MerchantFrame:IsVisible() then pane=8
        elseif ClassTrainerFrame and ClassTrainerFrame:IsVisible() then pane=9 end
        local bindPrompt=StaticPopup1 and StaticPopup1:IsVisible() and StaticPopup1.which=='CONFIRM_BINDER'
        local locked=(GameMenuFrame:IsVisible() or CinematicFrame and CinematicFrame:IsVisible() or
             StaticPopup1 and StaticPopup1:IsVisible() and not bindPrompt or
             StaticPopup2 and StaticPopup2:IsVisible() or StaticPopup3 and StaticPopup3:IsVisible() or
             StaticPopup4 and StaticPopup4:IsVisible() or
             TradeFrame and TradeFrame:IsVisible() or GetCurrentKeyBoardFocus and GetCurrentKeyBoardFocus()) and 1 or 0
        """;
    private const string Query=InterfaceState+"\n"+"""
        local q={}
        if GetQuestsCompleted then GetQuestsCompleted(q) end
        local finished={}
        for id,done in pairs(q) do if done then table.insert(finished,id) end end
        local fields={math.floor(GetTime()*1000)%100000000,pane,locked,table.concat(finished,','),GetItemCount(4739),
            GetItemCount(4740),GetItemCount(4770),GetItemCount(10459)}
        local function extras()
        local function equipped(slot)
            return tonumber(string.match(GetInventoryItemLink('player',slot) or '','item:(%d+)'))
        end
        local map='-'
        if Minimap and Minimap:IsVisible() then
            local x,y=Minimap:GetCenter()
            local scale=Minimap:GetEffectiveScale()/UIParent:GetEffectiveScale()
            local w,h=UIParent:GetWidth(),UIParent:GetHeight()
            if x and y and h>0 then
                map=table.concat({(w-x*scale)/w,1-y*scale/h,Minimap:GetWidth()*scale/(2*w),w/h,
                    Minimap:GetZoom(),GetCVar('rotateMinimap') or 0,(IsIndoors and IsIndoors()) and 1 or 0},',')
            end
        end
        table.insert(fields,map)
        local start,duration,enable=GetItemCooldown(6948)
        local ready=GetItemCount(6948)>0 and enable==1 and (start==0 or start+duration<=GetTime())
        table.insert(fields,ready and 1 or 0)
        local ss,sd,se=GetSpellCooldown(20549)
        local stomp=ss and sd and se==1 and (ss==0 or ss+sd<=GetTime())
        local water=#waterCount#
        local drops,lootSlotCount={},0
        local units,partial,stacks,complete=0,{},{},true
        for bag=0,4 do
            local full=GetContainerNumFreeSlots(bag)==0
            for slot=1,GetContainerNumSlots(bag) do
                local link=GetContainerItemLink(bag,slot)
                local texture,count=GetContainerItemInfo(bag,slot)
                if texture and not link then complete=false end
                if link then
                    local id=string.match(link,'item:(%d+)')
                    units=units+(count or 0)
                    if id and count and count>0 then table.insert(stacks,id..':'..count) else complete=false end
                    if id and count and full then
                        local maximum=select(8,GetItemInfo(link))
                        if maximum and maximum>count then table.insert(partial,id) end
                    end
                end
            end
        end
        if pane==1 and GetLootSlotLink then
            lootSlotCount=GetNumLootItems()
            for i=1,lootSlotCount do
                local id=string.match(GetLootSlotLink(i) or '','item:(%d+)')
                if id then table.insert(drops,id) end
            end
        end
        local function medical()
            #medicine#
        end
        local medOk,med=pcall(medical)
        table.insert(fields,table.concat({GetBindLocation() or '',GetSubZoneText() or '',bindPrompt and 1 or 0,stomp and 1 or 0,water,UnitFactionGroup('player')=='Alliance' and 3 or 5,spellClocks(),IsOutdoors() and 1 or 0,table.concat(drops,','),medOk and med or '',units,table.concat(partial,','),complete and table.concat(stacks,',') or '?',lootSlotCount},'~'))
        local drinking,eating=0,0
        for i=1,40 do
            local name,_,_,_,_,_,_,_,_,_,id=UnitBuff("player",i)
            if not name then break end
            if name=='Питье' or name=='Питьё' or name=='Drink' or name==GetSpellInfo(432) or id==430 or id==431 then drinking=1 end
            if name=='Еда' or name=='Пища' or name=='Food' or name==GetSpellInfo(433) then eating=2 end
        end
        table.insert(fields,drinking+eating)
        table.insert(fields,equipped(5) or 0)
        local slots={}
        for slot=1,18 do
            local entry=equipped(slot)
            table.insert(slots,entry or (GetInventoryItemTexture and GetInventoryItemTexture('player',slot) and '?') or 0)
        end
        table.insert(fields,table.concat(slots,','))
        end
        local ok,err=pcall(extras)
        if not ok then
            while #fields>8 do table.remove(fields) end
            for _,value in ipairs({'-',0,'!',0,0,''}) do table.insert(fields,value) end
        end
        table.insert(fields,GetMoney())
        local menu='-'
        if pane==7 or pane==5 then
            local function stamp(...)
                local n=select('#',...)
                local key=n
                for i=1,n do
                    local val=select(i,...)
                    if type(val)=='string' then
                        for j=1,#val do key=(key*131+string.byte(val,j))%2147483629 end
                    end
                end
                return n..':'..key
            end
            if pane==7 then
                menu=stamp(GetGossipAvailableQuests())..','..stamp(GetGossipActiveQuests())
            else
                menu=GetNumAvailableQuests()..','..GetNumActiveQuests()
            end
        end
        table.insert(fields,menu)
        for i=1,GetNumQuestLogEntries() do
            local _,_,_,_,header,_,done,_,id=GetQuestLogTitle(i)
            if not header and id and id>0 then
                local n=GetNumQuestLeaderBoards(i)
                if n==0 then table.insert(fields,id..','..(done or 0)..',0,-1') end
                for j=1,n do
                    local desc,kind=GetQuestLogLeaderBoard(j,i)
                    local x,y=string.match(desc or '', '(%d+)%s*/%s*(%d+)')
                    table.insert(fields,id..','..(done or 0)..','..(x or 0)..','..(y or 0)..','..(kind=='monster' and 1 or 0))
                end
            end
        end
        local payload=table.concat(fields,'|')
        local parts={tostring(#payload)}
        local first=1
        while first<=#payload do
            if #parts>128 then return end
            local last=math.min(first+479,#payload)
            while last<#payload and math.floor(string.byte(payload,last+1)/64)==2 do
                last=last-1
                if last<first then return end
            end
            parts[#parts+1]=#parts..':'..string.sub(payload,first,last)
            first=last+1
        end
        return unpack(parts)
        """;

    // Combat needs live health, units, auras and UI ownership, not a bag, NPC,
    // crafting and quest-log rescan. Refresh the full snapshot on the first peaceful pulse.
    private readonly PatrolModel patrols=new();
    private bool previousCombat;
    private static readonly string CombatQuery=BindSpells(InterfaceState+"\n"+"""
        local ss,sd,se=GetSpellCooldown(20549)
        local ready=ss and sd and se==1 and (ss==0 or ss+sd<=GetTime())
        local p=#potion#
        local n=0
        if p>0 then
            local t,d,on=GetItemCooldown(p)
            n=GetItemCount(p)
            if not (on==1 and t and d and (t==0 or t+d<=GetTime())) then n=-n end
        end
        return table.concat({math.floor(GetTime()*1000)%100000000,pane,locked,bindPrompt and 1 or 0,ready and 1 or 0,spellClocks(),n},'|')
        """);

    private void PulseClock(string token)
    {
        if(!int.TryParse(token,out int current) || current is <0 or >=100000000)
            throw new MissingHeartbeatException();
        Clock=current;
    }

    // Reconnecting must not depend on the inventory scan which just timed out.
    // This token proves liveness only. It never substitutes for a UI or combat poll.
    internal void CheckClock()=>PulseClock(Lua.GetReturnVal<string>(
        "return tostring(math.floor(GetTime()*1000)%100000000)",0)??"");

    private bool LivePoll(double time,bool recovery)
    {
        if(supplies==null || supplies.BindPrompt) return false;
        // A changed interface requires a full poll, including a newly opened
        // merchant. Never substitute a cached quest, loot or trainer dialog.
        string? expected=ui.Pane switch {Pane.None=>"0",Pane.Merchant when recovery=>"8",_=>null};
        if(expected==null) return false;
        var f=Lua.GetReturnVal<string>(Medicine.CombatPoll(CombatQuery),0)?.Split('|');
        if(f is not {Length:7} || f[1]!=expected || f[3]!="0") return false;
        Medicine.ReadPotion(f[6]);
        PulseClock(f[0]);
        blocked=f[2]!="0" || f[3]!="0";
        stompReady=f[4]=="1";
        ReadCooldowns(f[5],time);
        return true;
    }

    private void Poll(LocalPlayer me,double time)
    {
        if(time>=nextQuery)
        {
            if(!subscribed && !history)
            {
                Lua.Events.AttachEvent(HistoryEvent,OnHistory);
                subscribed=true;
            }
            Lua.DoString("if QueryQuestsCompleted then QueryQuestsCompleted() end");
            nextQuery=time+(history?60:8);
        }
        var parts=Lua.GetReturnValues(ReadUi);
        var payload=PollReply.Join(parts) ??
            throw new MissingHeartbeatException($"Неполный ответ опроса · получено частей с заголовком: {parts?.Count??0}");
        var fields=payload.Split('|');
        if(fields.Length<16) throw new MissingHeartbeatException($"Неполный снимок · полей: {fields.Length}");
        PulseClock(fields[0]);
        var bind=fields[10].Split('~');
        Medicine.Read(bind.ElementAtOrDefault(9));
        bagUnits=int.TryParse(bind.ElementAtOrDefault(10),out int units)?units:null;
        itemCounts=InventoryEvidence.Counts(bind.ElementAtOrDefault(12),bagUnits);
        openStacks=bind.ElementAtOrDefault(11)?.Split(',').Select(Number).Where(id=>id>0).Distinct().ToArray();
        bool prompt=bind.ElementAtOrDefault(2)=="1";
        stompReady=bind.ElementAtOrDefault(3)=="1";
        ReadCooldowns(bind.ElementAtOrDefault(6),time);
        Transport.Outdoors=bind.ElementAtOrDefault(7)=="1";
        groupMask=bind.ElementAtOrDefault(5)=="3"?3:5;
        int water=bind.Length>=5 && int.TryParse(bind[4],out var count)?count:-1;
        blocked=fields[2]!="0" || prompt && !Services.Binding(time);
        foreach(var id in fields[3].Split(',').Select(Number).Where(id=>id>0)) rewards.Add(id);
        // A new high-level character can legitimately have no rewards. Read
        // back the game list after its own completion event before trusting it.
        history=rewards.Count>0 || historyConfirmed;
        if(history) EndHistory();
        int[] tracked=[747,752,757,3376];
        radar=ReadRadar(fields[8]);
        if(!StyxWoW.IsInWorld || !me.IsValid) throw new MissingHeartbeatException();
        if(time>=nextDrink && !me.Combat && (me.ManaPercent<85 || me.HealthPercent<90 || supplies==null || supplies.Water!=water || water>0 && drink==0))
        {
            nextDrink=time+3;
            drink=(int)(Styx.Logic.Inventory.Consumable.GetBestDrink(false)?.Entry??0);
            food=(int)(Meals.Best(me.Level)?.Entry??0);
        }
        var gearIds=ProfessionFrame.Gear(fields[13]);
        var equipped=gearIds??fields[13].Split(',').Select(Number).ToArray();
        var wear=gear.Scan(me,time);
        int rest=Number(fields[11]);
        supplies=new(fields[9]=="1",bind[0],drink,(rest&1)!=0,
            wear,Number(fields[12]),food,(rest&2)!=0,gear.Weapon,gear.Weapons,equipped,bind.ElementAtOrDefault(1)??"",prompt,water);
        List<Shop> shops=[];
        Transport.Flights.Begin();
        Weapons.Begin();
        sources=Sources(me,time,shops).ToArray();
        if(Pilot.LocalMap((int)me.MapId)) Transport.Flights.Observe(me);
        meat=int.Parse(fields[4]);feathers=int.Parse(fields[5]);belts=int.Parse(fields[6]);heads=int.Parse(fields[7]);
        slots=(int)me.FreeNormalBagSlots;
        var quests=me.QuestLog.GetAllQuests();
        Book=quests.Select(q=>(int)q.Id).ToArray();
        phases.Clear();
        List<Objective> counts=[];
        HashSet<int> deliveries=[];
        foreach(var line in fields.Skip(16))
        {
            var v=line.Split(',');
            if(v.Length is not (4 or 5) || !int.TryParse(v[0],out int id)) continue;
            if(v[3]=="-1") deliveries.Add(id);
            phases[id]=v[1] switch {"1" or "true"=>Stage.Ready,"-1"=>Stage.Failed,_=>Stage.Active};
            if(int.TryParse(v[2],out int x)&&int.TryParse(v[3],out int y)&&y>0) counts.Add(new(id,x,y,v.ElementAtOrDefault(4)=="1"));
        }
        objectives=counts.ToArray();
        foreach(int id in tracked.Concat(Book).Distinct())
        {
            if(phases.ContainsKey(id)) continue;
            var q=quests.FirstOrDefault(q=>q.Id==id);
            phases[id]=q!=null?(q.IsFailed?Stage.Failed:q.IsCompleted?Stage.Ready:Stage.Active):
                rewards.Contains(id)?Stage.Rewarded:history||me.Level==1?Stage.Absent:Stage.Unknown;
        }
        journal=Book.Union(phases.Where(x=>x.Value is Stage.Ready or Stage.Active or Stage.Failed).Select(x=>x.Key))
            .Select(id=>new JournalEntry(id,phases[id],deliveries.Contains(id))).ToArray();
        work=WorkCatalog.Resolve(journal,objectives,me);
        var wanted=work.SelectMany(t=>t.Objects).ToHashSet();
        resources=ObjectManager.GetObjectsOfType<WoWGameObject>(true,false)
            .Where(o=>o.IsValid && (wanted.Contains((int)o.Entry) && o.Distance<=88 ||
                !me.Combat && o.Distance<=45 && Cache((int)o.Entry)) && !o.InUse && o.IsChest)
            .Select(o=>new Resource(o.Guid,(int)o.Entry,At(o.Location),o.WithinInteractRange,
                Cache((int)o.Entry) && !wanted.Contains((int)o.Entry))).ToArray();
        int pane=int.Parse(fields[1]);
        string signature=pane+"/"+fields[15];
        if(pane is not (5 or 7) || menu!=signature)
        {
            ui=Window(pane,fields[15]);
            if(ui.Pane==Pane.Loot && bind.Length>=9)
                ui=ui with {LootItems=bind[8].Split(',').Select(Number).Where(id=>id>0).ToArray(),
                    LootSlots=int.TryParse(bind.ElementAtOrDefault(13),out var lootSlotCount) && lootSlotCount>0?lootSlotCount:null};
            // An offered quest may open the reward pane without a log entry.
            // Match the actual selected offer. Never infer completion from it.
            if(ui.Pane==Pane.Reward && selectedOffer>0 && ui.Quest==selectedOffer)
                ui=ui with {DirectReward=true};
            else if(ui.Pane!=Pane.Gossip || ui.Offers?.Contains(selectedOffer)!=true)
                selectedOffer=0;
            menu=signature;
        }
        WatchTrainer(ui.Pane==Pane.Trainer);
        camp=Services.Observe(me,shops.ToArray(),CampFrame.ReadCoins(fields[14]),ui.Pane,supplies.Wear,time);
        camp=camp with {ClassReviewed=Services.ClassReviewed};
        local=CheckKitchen?Weapons.Observe(me,ui.Pane,camp.Coins):null;
        if(CheckKitchen && !me.Combat && !me.IsActuallyInCombat)
            camp=camp with {Kitchen=Kitchen.Read(me,time)};
        if(camp.Professions is {} facts)
            camp=camp with {Professions=facts with {Equipment=gearIds,
                Stations=camp.Kitchen!=null?Kitchen.Stations:null}};
    }

    private static Minimap? ReadRadar(string text)
    {
        var v=text.Split(',');
        if(v.Length!=7) return null;
        float Parse(int i)=>float.TryParse(v[i],NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:0;
        if(Parse(2) is <.01f or >.4f || Parse(3) is <.5f or >5f) return null;
        return new(Parse(0),Parse(1),Parse(2),Parse(3),Number(v[4]),v[5]=="1",v[6]=="1");
    }

    private IEnumerable<Source> Sources(LocalPlayer me,double time,List<Shop> shops)
    {
        static Source Describe(WoWObject o,bool obj)
        {
            var flag=o.QuestGiverStatus;
            return new(o.Guid,(int)o.Entry,At(o.Location),obj,o.WithinInteractRange,
                flag is QuestGiverStatus.Available or QuestGiverStatus.LowLevelAvailable or QuestGiverStatus.AvailableRepeatable,
                flag is QuestGiverStatus.TurnIn or QuestGiverStatus.TurnInRepeatable,
                flag==QuestGiverStatus.Unavailable);
        }
        foreach(var u in ObjectManager.GetObjectsOfType<WoWUnit>(true,false))
        {
            if(Pilot.LocalMap((int)me.MapId) && Creature(u) && !u.Dead && u.Distance<=12 && u.IsFlightMaster && !Hostile(u,time))
                Transport.Flights.See(u);
            if(!Creature(u) || u.Dead || u.Distance>120 ||
                !(u.IsQuestGiver || u.IsVendor || u.IsInnkeeper || u.IsTrainer || u.IsClassTrainer) || Hostile(u,time)) continue;
            if(CheckKitchen && u.IsTrainer && u.IsFriendly) Weapons.See(u);
            if(u.IsQuestGiver) yield return Describe(u,false);
            if(Services.Describe(u,me) is { } shop) shops.Add(shop);
        }
        foreach(var o in ObjectManager.GetObjectsOfType<WoWGameObject>(true,false))
            if(o.IsValid && o.IsQuestGiver && o.Distance<=120) yield return Describe(o,true);
    }

    private Dialog Window(int state,string signature)
    {
        if(state==0) return new();
        if(state==8) return new(Pane.Merchant);
        if(state==9) return new(Pane.Trainer);
        if(state==1) return new(Pane.Loot,LootId:LootFrame.Instance.LootingObjectGuid);
        var q=QuestFrame.Instance;
        if(state is 5 or 7)
        {
            offers.Clear();
            turnIns.Clear();
            if(state==5)
            {
                int i=0;
                foreach(var id in q.AvailableQuests) offers[(int)id]=++i;
                i=0;
                foreach(var id in q.ActiveQuests) turnIns[(int)id]=++i;
            }
            else
            {
                var g=GossipFrame.Instance;
                var counts=signature.Split(',');
                if(!counts[0].StartsWith("0:",StringComparison.Ordinal))
                    foreach(var item in g.AvailableQuests??[]) if(item.Id>0) offers[item.Id]=item.Index+1;
                if(!counts[1].StartsWith("0:",StringComparison.Ordinal))
                    foreach(var item in g.ActiveQuests??[]) if(item.Id>0) turnIns[item.Id]=item.Index+1;
            }
            return new(Pane.Gossip,Offers:offers.Keys.ToArray(),TurnIns:turnIns.Keys.ToArray(),Greeting:state==5);
        }
        var pane=state switch {2=>Pane.Offer,3=>Pane.Progress,4=>Pane.Reward,_=>Pane.Other};
        if(pane!=Pane.Reward) return new(pane,(int)q.CurrentShownQuestId);
        var choices=Rewards();
        return new(pane,(int)q.CurrentShownQuestId,Rewards:choices.Length,Choices:choices);
    }

    public static Choice[] Rewards()
    {
        const string code="""
            local info={}
            for i=1,GetNumQuestChoices() do
                local _,_,quantity,_,usable=GetQuestItemInfo("choice",i)
                local link=GetQuestItemLink("choice",i)
                local id=string.match(link or '','item:(%d+)') or '0'
                local val=0
                if link then
                    local _,_,_,ilvl,_,_,_,_,loc,_,sell=GetItemInfo(link)
                    local slot=({INVTYPE_WAIST=6,INVTYPE_HAND=10,INVTYPE_LEGS=7,INVTYPE_WEAPON=16,
                        INVTYPE_2HWEAPON=16,INVTYPE_WEAPONMAINHAND=16})[loc or '']
                    local current=slot and GetInventoryItemLink('player',slot)
                    local old=current and select(4,GetItemInfo(current)) or 0
                    val=math.max(0, (ilvl or 0)-(old or 0))*10000+(sell or 0)
                end
                table.insert(info,id..','..(usable and 1 or 0)..','..val..','..(quantity or 0))
            end
            return 'ok|'..table.concat(info,'|')
            """;
        var result=Lua.GetReturnVal<string>(code,0)??"";
        if(!result.StartsWith("ok|",StringComparison.Ordinal)) return [new(0,0,0,false)];
        return result[3..].Split('|',StringSplitOptions.RemoveEmptyEntries).Select((line,i)=>
        {
            var v=line.Split(',');
            int item=int.Parse(v[0]);
            return new Choice(i+1,item,int.Parse(v[2]),item>0 && v[1]=="1" && item is not (4910 or 10635 or 1383 or 5777))
                {Quantity=v.Length==4 && int.TryParse(v[3],out int count) && count>0 ? count : null};
        }).ToArray();
    }

    public WoWSpell? Spell(int id)=>known.Values.FirstOrDefault(s=>s.Id==id);
    private void ReadSkills(LocalPlayer me,double time)
    {
        if(time<nextSkills) return;
        var book=me.KnownSpells;
        fishingSpell=book.Where(k=>k.Id is 7620 or 7731 or 7732 or 18248 or 33095 or 51294)
            .Select(k=>k.Id).DefaultIfEmpty().Max();
        if(Pilot.LocalMap((int)me.MapId)) Transport.Refresh(book);
        known.Clear();
        foreach(int key in SpellKeys)
        {
            var name=WoWSpell.FromId(key)?.Name;
            var spell=book.Where(s=>s.Id==key || !string.IsNullOrEmpty(name) && s.Name==name)
                .OrderByDescending(s=>s.Level).ThenByDescending(s=>s.Id).FirstOrDefault();
            if(spell!=null) known[key]=spell;
        }
        skills=known.Select(pair=>new Ability(pair.Key,pair.Value.Id,Math.Max(0,pair.Value.PowerCost),
            (int)pair.Value.CastTime,pair.Value.MaxRange,RankLabel:pair.Value.Rank is {Length:>0} rank?rank:null,
            RequiredForm:pair.Key==20549?null:0)).Select(WithCooldown).ToArray();
        nextSkills=time+8;
    }

    public static bool Relevant(int entry)=>entry is 2952 or 2953 or 2955 or 2980 or 2981 or 2982 or 2991 or 3209 or 8554;
    public static bool Creature(WoWUnit unit)=>unit is not WoWPlayer && unit.IsValid && !unit.IsPlayer && !unit.IsPet;
    public static bool Attacking(WoWUnit unit,LocalPlayer me)=>
        unit.Combat && !unit.Dead && unit.Attackable &&
        (unit.CurrentTargetGuid==me.Guid || me.Combat && unit.TaggedByMe &&
         (unit.Fleeing || unit.CurrentTargetGuid==0 && me.CurrentTargetGuid==unit.Guid)) && !unit.IsFriendly;
    private bool Aura(WoWUnit u,int id)=>known.TryGetValue(id,out var spell) && u.HasAura(spell.Id);
    private IEnumerable<Actor> Nearby(LocalPlayer me,double now,bool combat)
    {
        if(sight.Count>300) sight.Clear();
        foreach(var u in ObjectManager.GetObjectsOfType<WoWUnit>(true,false))
        {
            if(!u.IsValid || u.Guid==me.Guid || u.Distance>92 || !Creature(u)) continue;
            int entry=(int)u.Entry;
            bool threat=Attacking(u,me),important=work.Any(t=>t.Creatures.Contains(entry));
            bool mine=u.Dead && u.CanLoot && u.KilledByMe;
            bool exhausted=u.Dead && !u.CanLoot && u.Distance<7 && u.KilledByMe;
            bool recipient=Pilot.ItemUses.Any(t=>t.Target==entry && work.Any(w=>w.Quest==t.Quest && w.Current>=w.Need));
            if(!threat && !mine && !exhausted && (u.Dead || u.IsQuestGiver && !recipient)) continue;
            bool hostile=!u.Dead && Hostile(u,now);
            bool experience=!recipient && !threat && !combat && !u.Dead && u.Distance<(me.Level>=Snapshot.SoloHuntStart?40:32) &&
                u.Level<=Snapshot.ExperienceCeiling(me.Level) && u.Level>Snapshot.GrayLevel(me.Level) && !u.Elite &&
                (u.IsBeast || u.IsHumanoid || me.Level>=Snapshot.SoloHuntStart && !u.IsCritter && !u.IsTotem && !u.IsNonCombatPet) &&
                !u.IsFriendly && !u.IsGuard && !u.IsVendor && !u.IsTrainer && u.Attackable;
            if(!threat && !important && !mine && !exhausted && !hostile && !experience && !recipient && !(u.Distance<10 && u.Attackable && !u.IsFriendly)) continue;
            // A live quest source can be guarded by a creature absent from the kill list.
            // Only query spell sight for relevant actors inside casting distance.
            if(!combat && hostile && !important && CheckGuards && (sources.Length>0 || resources.Length>0))
            {
                var pos=At(u.Location);
                float aggro=u.MyAggroRange;
                important=sources.Any(source=>(source.Available || source.TurnIn) && !source.Reach &&
                    (Passage.Covers(pos,aggro,source.Pos) || Passage.Screens(pos,aggro,At(me.Location),source.Pos))) ||
                    resources.Any(node=>node.Cache
                        ? Passage.Covers(pos,aggro,node.Pos) || Passage.Screens(pos,aggro,At(me.Location),node.Pos)
                        : Passage.Covers(pos,aggro,node.Pos) && work.Any(w=>w.Current<w.Need && w.Objects.Contains(node.Entry)));
            }
            bool blocker=hostile && !combat && !recipient && !u.Elite && u.Distance<32 &&
                u.Attackable && !u.IsFriendly && !u.IsGuard && !u.IsVendor && !u.IsTrainer && !u.IsCritter;
            bool visible=false;
            if((threat || !combat && (important || recipient || experience || blocker)) && !u.Dead && u.Distance<32)
            {
                if(!sight.TryGetValue(u.Guid,out var old) || old.until<=now)
                    sight[u.Guid]=old=(now+.22,u.InLineOfSpellSight);
                visible=old.sight;
            }
            var profile=Assistance.CombatFor(entry);
            bool checkAuras=threat || profile.Plain && visible && !combat && !u.Dead && !u.TaggedByOther;
            yield return new(u.Guid,entry,At(u.Location),u.Level,threat,hostile,
                !recipient && (important || experience || blocker) && !u.Dead && !u.Combat && u.Attackable && !u.TaggedByOther,visible,
                u.WithinInteractRange,u.Dead,mine,
                (int)u.HealthPercent,checkAuras && Aura(u,8921),checkAuras && Aura(u,339),hostile?u.MyAggroRange:0,u.IsWithinMeleeRange,
                u.CurrentHealth,u.Elite,u.Stunned,experience,u.IsBeast,KnownMelee:profile.Plain,Ranged:profile.Ranged){Blocker=blocker,Exhausted=exhausted};
        }
    }
    public Snapshot Read(LocalPlayer me,long seq,double time,bool resync=false,bool quick=false)
    {
        refreshedReaction=false;
        if(time>=nextTrim)
        {
            nextTrim=time+20;
            foreach(var id in factions.Where(x=>x.Value.until<time-30).Select(x=>x.Key).ToArray())
                factions.Remove(id);
        }
        bool combat=me.Combat || me.IsActuallyInCombat;
        FullScan=false;
        if(resync || time>=nextSample || combat!=previousCombat)
        {
            bool light=combat || (resync?quick:time<nextWorld) && combat==previousCombat;
            previousCombat=combat;
            long began=System.Diagnostics.Stopwatch.GetTimestamp();
            if(light && LivePoll(time,resync))
            {
                // Give the reply a fresh health/target read before another Lua round trip.
                double elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalSeconds;
                nextSample=time+elapsed+.12;
            }
            else
            {
                Poll(me,time);
                // Leave room for several live heartbeats after a slow inventory
                // read. A change of pane, command or combat end forces refresh.
                double elapsed=System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalSeconds;
                double finished=time+elapsed;
                slowWorld=elapsed>.20?Math.Min(slowWorld+1,3):0;
                // Repeated expensive scans must leave enough uninterrupted live
                // ticks to settle the link. Interaction and pane changes bypass this.
                double interval=ui.Pane!=Pane.None || time<fastUntil?.105:
                    slowWorld switch {0=>.32,1=>1.2,2=>3,_=>6.5};
                nextWorld=finished+interval;
                nextSample=finished+Math.Min(.16,interval);
                FullScan=true;
            }
        }
        if(!FullScan) sources=reach.Update(sources,At(me.Location),combat,static source=>InRange(source)!=null);
        if(!combat || known.Count==0) ReadSkills(me,time);
        var life=new Vital(me.CurrentMana,me.MaxMana,skills,SpellManager.GlobalCooldown,Aura(me,774),Aura(me,467),
            me.CastingSpellId,me.Rooted || me.Stunned,known.TryGetValue(1126,out var mark) && me.HasAura(mark.Name),
            me.MaxHealth,me.Stunned,me.Silenced,stompReady);
        return patrols.Update(new(seq,time,At(me.Location),phases[747],phases[752],Nearby(me,time,combat).ToArray(),ui,
            meat,feathers,slots,me.Level,(int)me.HealthPercent,(int)me.ManaPercent,
            combat,me.IsMoving,me.IsCasting,known.ContainsKey(5185),
            me.Dead || me.IsGhost,(int)me.MapId,(int)me.ZoneId,Rite:phases[757],Belts:belts,
            Chief:phases[3376],Heads:heads,Vitals:life,Objectives:objectives,Facing:me.Rotation,Blocked:blocked,
            Sources:sources,Journal:journal,Completed:rewards.ToArray(),Radar:radar,Bag:supplies,Target:me.CurrentTargetGuid,Camp:camp,Work:work,Resources:resources,GroupMask:groupMask,Form:(int)me.Shapeshift,
            Local:local,Travel:Pilot.LocalMap((int)me.MapId)?Transport.Read(me):null)
            {Fishing=combat || me.IsMoving?null:Fishing(me),Medicine=CheckKitchen?Medicine.Stock:null,
                BagUnits=bagUnits,InventoryTracked=true,ItemCounts=itemCounts,OpenStacks=slots==0?openStacks:null,
                Xp=me.CurrentXP,NextXp=me.XPToNextLevel,HealthPoints=me.CurrentHealth,AutoAttacking=me.IsAutoAttacking});
    }
}

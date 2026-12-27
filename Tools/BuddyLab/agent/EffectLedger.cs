using System.Globalization;

internal sealed record CombatTotals(long Damage=0,long Overkill=0,long SelfHealing=0,long Overheal=0,
    long DamageEvents=0,long HealEvents=0)
{
    // Wrath CLEU has eight common fields. The spell prefix adds three,
    // environmental damage one and melee swings none.
    internal CombatTotals Include(object[] args,ulong owner)
    {
        if(owner==0 || args.Length<10 || args[1] is not string kind ||
            !SpellSignal.GuidValue(args[5],out var target) || target!=owner) return this;
        bool heal=kind is "SPELL_HEAL" or "SPELL_PERIODIC_HEAL";
        int offset=kind switch {
            "SWING_DAMAGE"=>8, "ENVIRONMENTAL_DAMAGE"=>9,
            "SPELL_DAMAGE" or "RANGE_DAMAGE" or "SPELL_PERIODIC_DAMAGE" or
                "DAMAGE_SHIELD" or "SPELL_HEAL" or "SPELL_PERIODIC_HEAL"=>11,
            _=>-1
        };
        if(offset<0 || args.Length<=offset+1 ||
            args[offset] is not double amount || !(amount>=0 && amount<=int.MaxValue) || amount!=(int)amount ||
            args[offset+1] is not double excess || !(excess>=(heal?0:-1) && excess<=amount) || excess!=(int)excess)
            return this;
        if(!heal) return this with {Damage=Damage+(int)amount,Overkill=Overkill+Math.Max(0,(int)excess),
            DamageEvents=DamageEvents+1};
        return SpellSignal.GuidValue(args[2],out var caster) && caster==owner?
            this with {SelfHealing=SelfHealing+(int)amount,Overheal=Overheal+(int)excess,HealEvents=HealEvents+1}:this;
    }
}

// Small, non-identifying subset of Wrath combat events. Ignore unknown formats.
// Destination 0 is self. Null is reserved for an interrupted own cast with no target in the event.
internal sealed record SpellSignal(int Rank,ulong? Target,string Kind)
{
    internal static bool GuidValue(object value,out ulong guid)
    {
        guid=0;
        return value is string id && id.StartsWith("0x",StringComparison.OrdinalIgnoreCase) &&
            ulong.TryParse(id.AsSpan(2),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out guid);
    }
    // Only new direct NPC hits authorize recovery onto a known trail.
    // A bleed, reflected spell, fall or old combat flag cannot identify a pursuer.
    internal static ulong DirectAttacker(object[] args,ulong owner)
    {
        if(owner==0 || args.Length<10 || !GuidValue(args[5],out var victim) || victim!=owner ||
            !GuidValue(args[2],out var unit) || unit>>48!=0xF130) return 0;
        int amount=args[1] switch {"SWING_DAMAGE"=>8,"SPELL_DAMAGE" or "RANGE_DAMAGE"=>11,_=>-1};
        return amount>=0 && args.Length>amount && args[amount] is double hit && hit is >0 and <=int.MaxValue ? unit:0;
    }
    public static SpellSignal? Decode(object[] args,ulong owner)
    {
        if(args.Length<11 || args[1] is not string kind || !GuidValue(args[5],out var target)) return null;
        if(kind=="SPELL_INTERRUPT" && target==owner && args.Length>11 && args[11] is double interrupted)
            return new((int)interrupted,null,"interrupted");
        if(!GuidValue(args[2],out var source) || source!=owner || args[8] is not double rank) return null;
        var effect=kind switch
        {
            "SPELL_HEAL"=>"heal",
            "SPELL_DAMAGE"=>"damage",
            "SPELL_AURA_APPLIED" or "SPELL_AURA_REFRESH"=>"aura",
            "SPELL_MISSED" when args.Length>11 && args[11] is "IMMUNE"=>"immune",
            "SPELL_MISSED" when args.Length>11 && args[11] is "RESIST"=>"resisted",
            _=>null
        };
        return effect==null?null:new((int)rank,target==owner?0:target,effect);
    }
}

internal sealed record Resolution(long Seq,string Result,string Evidence,
    int Revision=1,string? Previous=null,bool Final=true,bool Late=false);

// The adapter sees the live snapshot just before dispatch. Player must keep
// the original quote instead of treating the first readback as its baseline.
internal static class ServiceEvidence
{
    internal const double CraftSeconds=8,MealSeconds=17;

    internal static int Count(Snapshot s,ActionPlan a)=>a.Op==Op.StockWater ? s.Bag?.Water??-1 :
        s.Camp?.Kitchen?.Dishes.FirstOrDefault(d=>d.Item==a.Spell)?.Needs?
            .FirstOrDefault(n=>n.Item==a.Item)?.Owned??-1;

    internal static bool Indirect(string proof)=>proof is "trainer_offer_removed" or "journal_rewarded";
    internal static bool Confirmed(Snapshot before,Snapshot now,ActionPlan a)=>
        Read(before,now,a) is {} proof && !Indirect(proof);

    internal static string? Read(Snapshot before,Snapshot now,ActionPlan a)
    {
        if(now.Dead || now.LinkRecovering || before.Map!=now.Map) return null;
        if(a.Trade!=null) return TradeEvidence.Read(before,now,a);
        if(a.Op==Op.Claim) return Reward(before,now,a);
        if(a.Op==Op.StudySkill && a.Course is {Skill:>0,Cost:>=0} course &&
            before.Local is {} local && now.Local is {} learned && local.City==learned.City &&
            local.Npcs.Any(n=>n.Id==a.Id && n.Lessons.Contains(course)) && !local.Skills.Contains(course.Skill) &&
            learned.Skills.Contains(course.Skill) && local.Coins-learned.Coins==course.Cost) return "skill_known";
        if(before.Camp is not {} old || now.Camp is not {} town) return null;
        long cost=(long)old.Coins-town.Coins;
        return a.Op switch
        {
            Op.MakeRoom when a.Sale is { } discarded && before.Slots==0 && now.Slots>0 &&
                old.Junk.Contains(discarded) && !town.Junk.Any(j=>j.Guid==discarded.Guid) && cost==0=>"space_freed",
            Op.MergeWater when a.Merge is { } merge && old.Merge==merge && town.Merge!=merge &&
                before.Bag is {Water:>=0} first && first.Water==now.Bag?.Water &&
                now.Slots>before.Slots && cost==0=>"water_stacked",
            Op.Sell when a.Sale is {Count:>0,Price:>0} sale && old.Junk.Contains(sale) &&
                !town.Junk.Any(j=>j.Guid==sale.Guid) && -cost==(long)sale.Price*sale.Count=>"sale_paid",
            Op.StockWater or Op.StockReagent when a.Pack is {Quantity:>0,Price:>0} pack &&
                cost==pack.Price && Stocked(before,now,a,pack)=>"stock_paid",
            Op.BuyBag when a.Pouch is {Owned:0,Price:>0} buy && old.Pouch==buy && a.Item==buy.Item && cost==buy.Price &&
                town.Pouch is {Owned:1} bought && bought.Item==buy.Item=>"bag_paid",
            Op.EquipBag when a.Pouch is { } fit && old.Pouch==fit && cost==0 &&
                town.Pouch?.EquippedFrom(fit)==true=>"bag_equipped",
            Op.Equip when before.Bag?.Wear is {Slot:>0} u && a.Item==u.Item && u.Old!=u.Item &&
                before.Bag.Equipped?.ElementAtOrDefault(u.Slot-1)==u.Old &&
                now.Bag?.Equipped?.ElementAtOrDefault(u.Slot-1)==u.Item=>"gear_equipped",
            Op.BuyRecipe when a.Book is {Owned:false,Price:>0} buy && a.Item==buy.Item && cost==buy.Price &&
                old.Recipes?.Contains(buy)==true && town.Recipes?.Any(b=>b.Item==buy.Item &&
                    b.Spell==buy.Spell && b.Owned)==true=>"recipe_paid",
            Op.StudyRecipe when a.Book is {Owned:true,Known:false} used &&
                old.Recipes?.Contains(used)==true && town.Recipes?.Any(b=>b.Item==used.Item &&
                    b.Spell==used.Spell && b.Known && !b.Owned)==true=>"recipe_known",
            Op.Learn when a.Training is {Price:>=0} lesson && old.Lessons.Contains(lesson) &&
                cost==lesson.Price=>LessonReadback(old,town,now.Ui.Pane,a.Id,lesson),
            Op.TakeFlight when before.Travel?.Taxi is {Open:true,Flying:false} taxi && taxi.Master==a.Id &&
                now.Travel?.Taxi?.Flying==true && a.Item>0 && cost==a.Item &&
                taxi.Links.Any(x=>x.Node==a.Node && x.Fare==a.Item)=>"flight_paid",
            Op.ConfirmHome when before.Bag is {BindPrompt:true} prior &&
                now.Bag is {BindPrompt:false,Bind.Length:>1} bag && bag.Bind!=prior.Bind &&
                bag.Bind==bag.Area && town.Shops.Any(x=>x.Id==a.Id && x.Inn && x.Reach)=>"home_changed",
            Op.Cook when TradeEvidence.Crafted(before,now,a.Item)=>"product_increased",
            Op.EatBuff when old.Kitchen is {Fed:false,Count:>0} meal && meal.Food==a.Item &&
                town.Kitchen is {Fed:true} fed && (fed.Food==meal.Food ? fed.Count==meal.Count-1 :
                    meal.Count==1 && fed.Food==0 && fed.Count==0)=>"fed_after_portion",
            _=>null
        };
    }

    private static bool Stocked(Snapshot before,Snapshot now,ActionPlan a,WaterPack pack)
    {
        int count=Count(before,a);
        var offers=a.Op==Op.StockWater?before.Camp?.Water:before.Camp?.Reagents;
        if(count<0 || pack.Item!=a.Item || offers?.Contains(pack)==false ||
            Count(now,a)!=(long)count+pack.Quantity || a.Op==Op.StockWater && Count(now,a)>WaterPack.Target)
            return false;
        // Old captures counted water collectively. Never downgrade a new capture
        // to that weaker check because one of the two item maps is missing.
        return !before.InventoryTracked && !now.InventoryTracked && before.ItemCounts==null && now.ItemCounts==null ||
            now.ItemUnits(a.Item)-before.ItemUnits(a.Item)==pack.Quantity;
    }

    private static string? Reward(Snapshot before,Snapshot now,ActionPlan a)
    {
        if(a.Quest<=0 || now.Status(a.Quest)!=Stage.Rewarded ||
            before.Ui.Pane==Pane.Reward && before.Ui.Quest!=a.Quest) return null;
        bool direct=before.Ui is {Pane:Pane.Reward,DirectReward:true} && before.Status(a.Quest)==Stage.Absent;
        if(!direct && before.Status(a.Quest) is not (Stage.Ready or Stage.Active)) return null;
        if(before.Ui.Rewards==0 && a.Reward==0 && a.Item==0) return "rewarded";
        return RewardSelection.Selected(before.Ui,a) is {} selected &&
            before.ItemUnits(a.Item) is >=0 and int count &&
            now.ItemUnits(a.Item)>=(long)count+(selected.Quantity??1)?"rewarded":"journal_rewarded";
    }

    private static string? LessonReadback(CampFrame old,CampFrame town,Pane pane,ulong owner,Lesson lesson)
    {
        if(lesson.Trade!=0)
            return old.Skills?.Contains(lesson.Trade)==false && town.Skills?.Contains(lesson.Trade)==true
                ?"profession_learned":null;
        if(old.KnownLessonTokens!=null || town.KnownLessonTokens!=null)
            return old.KnownLessonTokens?.Contains(lesson.Token)==false &&
                town.KnownLessonTokens?.Contains(lesson.Token)==true?"lesson_known":null;
        // An old menu hash disappearing is indirect evidence only.
        return pane==Pane.Trainer && town.Loaded &&
            town.Shops.Any(x=>x.Id==owner && x.Reach && x.Trainer && x.Trade==0) &&
            !town.Lessons.Any(x=>x.Token==lesson.Token)?"trainer_offer_removed":null;
    }
}

internal static class LootEvidence
{
    internal const double Window=3,LateWindow=3;
    internal const float PositionTolerance=1;

    internal static bool Competing(Op op)=>op is Op.Claim or Op.Gather or Op.Learn or Op.Sell or Op.StudySkill or Op.TakeFlight or
        Op.BuyBag or Op.Cook or Op.Equip or Op.MakeRoom or Op.StockWater or Op.StockReagent or
        Op.BuyRecipe or Op.MergeWater or Op.MakeBandage or Op.Reel;
    internal static bool Owned(Snapshot before,ActionPlan a)=>a.Id!=0 &&
        (a.Op==Op.Interact && before.Ui.Pane==Pane.None ||
         a.Op==Op.TakeLoot && before.Ui.Pane==Pane.Loot && before.Ui.LootId==a.Id) &&
        before.Units.Any(u=>u.Id==a.Id && u.Dead && u.OwnLoot);

    internal static bool Empty(Snapshot now,ActionPlan a)=>now.Ui.Pane==Pane.None &&
        now.Units.Any(u=>u.Id==a.Id && u.Dead && !u.OwnLoot && u.Exhausted);

    internal static string? Outcome(Snapshot before,Snapshot now,ActionPlan a,double at,bool wasPartial=false)
    {
        double age=now.Time-at;
        if(age>Window+LateWindow) return "loot_timeout";
        var proof=Read(before,now,a);
        if(proof!=null) return proof;
        if(age<=Window) return null;
        if(!wasPartial && age<=Window+.75 && Empty(now,a)) return "loot_empty";
        return now.Slots==0 && now.Units.Any(u=>u.Id==a.Id && u.OwnLoot && !now.LootCapacity(u))
            ?"loot_no_capacity":"expired";
    }

    internal static string? Read(Snapshot before,Snapshot now,ActionPlan a)
    {
        var source=before.Units.FirstOrDefault(u=>u.Id==a.Id);
        if(source is not {Dead:true,OwnLoot:true} || before.Map!=now.Map || now.Dead || now.LinkRecovering ||
            now.Units.Any(u=>u.Id==a.Id && (!u.Dead || u.Entry!=source.Entry ||
                u.Pos.Distance(source.Pos)>=PositionTolerance)) ||
            now.Ui.Pane==Pane.Loot && now.Ui.LootId!=a.Id) return "loot_invalidated";
        bool open=now.Ui.Pane==Pane.Loot;
        int selected=a.Op==Op.TakeLoot?a.Item:0;
        bool credit=before.Work?.Any(w=>w.Item>0 && (selected==0 || selected==w.Item) && w.Creatures.Contains(source.Entry) &&
            now.Work?.Any(x=>x.Quest==w.Quest && x.Item==w.Item && x.Current>w.Current)==true)==true;
        bool gain=credit || (selected>0 ? now.ItemUnits(selected)>before.ItemUnits(selected) :
            before.Camp?.Coins>=0 && now.Camp?.Coins>before.Camp.Coins || StackGain(before,now));
        if(gain) return open || now.Units.Any(u=>u.Id==a.Id && u.OwnLoot)?"loot_partial":"loot_received";
        return a.Op==Op.Interact && open?"loot_open":null;
    }

    private static bool StackGain(Snapshot before,Snapshot now)
    {
        if(!before.InventoryTracked && !now.InventoryTracked && before.ItemCounts==null && now.ItemCounts==null)
            return before.BagUnits>=0 && now.BagUnits>before.BagUnits ||
                before.Bag?.Water>=0 && now.Bag?.Water>before.Bag.Water;
        if(before.ItemCounts==null || now.ItemCounts==null) return false;
        return before.Ui.LootItems is {Length:>0} items
            ? items.Any(id=>now.ItemUnits(id)>before.ItemUnits(id))
            : now.ItemCounts.Any(pair=>pair.Value>before.ItemUnits(pair.Key));
    }
}

internal sealed class EffectLedger
{
    // All attempts looking at the same physical transition share a scope.
    // A receipt Seq is ordered only within this ledger's session, independently
    // of the fresh frame used by the adapter just before the command was sent.
    private readonly record struct Scope(Op Kind,ulong Target=0,int Subject=0);
    private sealed class Pending(Receipt receipt,Snapshot before,bool stale)
    {
        internal readonly Receipt Receipt=receipt;
        internal readonly Snapshot Before=before;
        internal readonly bool Stale=stale;
        internal bool Replaced;
        internal readonly bool Loot=LootEvidence.Owned(before,receipt.Command);
        internal double LootReadbackAt=receipt.At;
        internal readonly Scope Key=Channel(before,receipt.Command);
        internal long ItemThreshold;
        internal bool Contested;
        internal readonly double Until=receipt.At+Window(before,receipt.Command);
        internal Resolution? Last,Reading;
        internal bool Eligible(Snapshot s)=>s.Seq>Before.Seq && s.Time>Receipt.At;

        internal Resolution Revise(Resolution next)
        {
            Last=next with {Revision=(Last?.Revision??0)+1,Previous=Last?.Result};
            return Last;
        }
    }
    private readonly List<Pending> pending=[];
    private long lastReceipt=long.MinValue,lastSnapshot=long.MinValue;
    private double lastTime=double.NegativeInfinity;

    private static Scope Channel(Snapshot before,ActionPlan a)=>a.Op switch
    {
        Op.Walk or Op.Kite or Op.Escape or Op.CloseRange=>new(Op.Walk),
        Op.Cast or Op.Heal or Op.Stomp=>new(Op.Cast,a.Op==Op.Cast?a.Id:0,
            before.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell)?.Base??a.Spell),
        Op.StockWater or Op.StockReagent or Op.BuyRecipe or Op.BuyBag or Op.Sell or
            Op.Learn or Op.StudySkill or Op.TakeFlight=>new(Op.Sell),
        Op.Accept or Op.Claim=>new(a.Op,Subject:a.Quest),
        Op.Interact or Op.TakeLoot=>new(Op.Interact,a.Id,a.Identity?.Life??0),
        Op.Cook or Op.MakeBandage or Op.Equip or Op.StudyRecipe=>new(a.Op,Subject:a.Item),
        _=>new(a.Op)
    };

    private static double Window(Snapshot before,ActionPlan a)=>a.Op switch
    {
        Op.Cook or Op.MakeBandage or Op.HarvestTrade=>ServiceEvidence.CraftSeconds,
        Op.EatBuff=>ServiceEvidence.MealSeconds,
        Op.Hearth=>14,
        Op.Mount=>3+(before.Travel?.CastMs??0)/1000d,
        Op.Cast or Op.Heal or Op.Stomp=>3+
            (before.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell)?.CastMs??0)/1000d,
        _=>LootEvidence.Window
    };

    public void Start(Receipt r,Snapshot before)
    {
        if(DecisionV2.Outcome(r)!="pending" || r.Seq<=lastReceipt) return;
        lastReceipt=r.Seq;
        var next=new Pending(r,before,before.Seq<lastSnapshot || before.Time<lastTime);
        // A skipped observation can hide the live frame between two corpses.
        // An explicit new life invalidates the old baseline even for the same GUID.
        if(next.Loot && !next.Stale && r.Command.Identity?.Life is {} life)
            foreach(var old in pending)
            {
                if(!old.Loot || old.Key.Target!=next.Key.Target || old.Receipt.Command.Identity?.Life is not int prior)
                    continue;
                if(prior!=life){old.Replaced=true;continue;}
                // A retry on the same, still-open stack can extend observation
                // of its closure. The first measured delta keeps its owner.
                if(!old.Replaced && old.Last?.Result=="partial" && r.At>=old.LootReadbackAt &&
                    r.At-old.LootReadbackAt<=LootEvidence.Window+LootEvidence.LateWindow &&
                    LootEvidence.Read(old.Before,before,old.Receipt.Command)=="loot_partial")
                    old.LootReadbackAt=r.At;
            }
        ReserveItems(next);
        pending.Add(next);
    }

    private void ReserveItems(Pending next)
    {
        if(next.Stale) return;
        var a=next.Receipt.Command;
        bool choice=a is {Op:Op.Claim,Item:>0};
        int? units=choice?next.Before.ItemUnits(a.Item):null;
        var quote=choice?RewardSelection.Selected(next.Before.Ui,a):null;
        if(choice) next.ItemThreshold=(long)(units??0)+(quote?.Quantity??1);
        long reserved=units??0;
        List<Pending>? overlapping=null;
        foreach(var old in pending)
        {
            if(old.Stale || old.Replaced || next.Before.Time>old.Until+LootEvidence.LateWindow) continue;
            var b=old.Receipt.Command;
            if(b is {Op:Op.Claim,Item:>0} && RewardSelection.MayDeliver(next.Before,a,b.Item) &&
                !(next.Before.ItemUnits(b.Item)>=old.ItemThreshold))
            {
                if(!choice){old.Contested=true;continue;}
                if(b.Quest==a.Quest) continue;
                (overlapping??=[]).Add(old);
                if(units==null || quote?.Quantity==null || old.Contested ||
                    RewardSelection.Selected(old.Before.Ui,b)?.Quantity==null) next.Contested=true;
                reserved=Math.Max(reserved,old.ItemThreshold);
            }
            else if(choice && b.Op!=Op.Claim && RewardSelection.MayDeliver(old.Before,b,a.Item))
                next.Contested=true;
        }
        if(overlapping==null) return;
        // All still-unresolved claims sharing a baseline need the combined quantity.
        // Keep this threshold even if the oldest receipt expires a frame earlier.
        next.ItemThreshold=reserved+(quote?.Quantity??1);
        foreach(var old in overlapping)
        {
            old.ItemThreshold=next.ItemThreshold;
            old.Contested|=next.Contested;
        }
    }

    public IEnumerable<Resolution> End(string reason)
    {
        var rows=pending.Select(p=>p.Revise(new(p.Receipt.Seq,reason,"ended_before_readback"))).ToArray();
        pending.Clear();
        return rows;
    }

    public IEnumerable<Resolution> Observe(Snapshot s)
    {
        if(s.Seq<=lastSnapshot || !double.IsFinite(s.Time) || s.Time<lastTime) return [];
        lastSnapshot=s.Seq;
        lastTime=s.Time;
        if(pending.Count==0) return [];
        // Decide ownership before changing the pending set. Retire overlapping
        // baselines too, even if only one has crossed its threshold on this frame.
        Dictionary<Scope,Pending>? owners=null;
        var signals=s.Signals is {Length:>0}?s.Signals.ToList():null;
        HashSet<int>? ambiguous=null;
        if(signals!=null)
        {
            // SPELL_INTERRUPT has no destination of the cast it interrupted.
            // Never assign an unscoped event just because one pending cast came first.
            foreach(var e in signals)
                if(e is {Target:null,Kind:"interrupted",Rank:>0} &&
                    pending.Count(x=>!x.Stale && x.Key.Kind==Op.Cast && x.Receipt.Command.Spell==e.Rank &&
                        x.Eligible(s) && s.Time<=x.Until)>1) (ambiguous??=[]).Add(e.Rank);
            if(ambiguous!=null) signals.RemoveAll(e=>e is {Target:null,Kind:"interrupted"} && ambiguous.Contains(e.Rank));
        }
        foreach(var p in pending)
        {
            p.Reading=p.Eligible(s)?Read(p,s,signals):null;
            if(p.Reading==null && ambiguous!=null && p.Key.Kind==Op.Cast && p.Eligible(s) &&
                ambiguous.Contains(p.Receipt.Command.Spell))
                p.Reading=new(p.Receipt.Seq,"unknown","ambiguous_interrupt",Final:false);
            if(p.Reading is not {Result:"confirmed" or "partial" or "opened" or "empty"}) continue;
            owners??=[];
            if(!owners.TryGetValue(p.Key,out var owner) ||
                owner.Reading?.Result=="partial" && p.Reading.Result=="confirmed") owners[p.Key]=p;
        }
        List<Resolution>? rows=null;
        foreach(var p in pending)
        {
            var next=p.Reading;
            if(p.Eligible(s) && owners!=null && owners.TryGetValue(p.Key,out var owner) && owner!=p)
                next=Overlap(p);
            if(next==null || p.Last is {} last && next.Result==last.Result &&
                next.Evidence==last.Evidence && next.Final==last.Final) continue;
            (rows??=[]).Add(p.Revise(next));
        }
        if(rows!=null) pending.RemoveAll(p=>p.Last?.Final==true);
        return rows??[];
    }

    private static Resolution Overlap(Pending p)=>p.Key.Kind switch
    {
        Op.Halt=>new(p.Receipt.Seq,"unknown","same_stop"),
        Op.Sell=>new(p.Receipt.Seq,"unknown","ambiguous_service_readback"),
        _=>new(p.Receipt.Seq,"superseded","overlapping_transition")
    };

    private Resolution? Read(Pending p,Snapshot s,List<SpellSignal>? signals)
    {
        var r=p.Receipt;
        var a=r.Command;
        var before=p.Before;
        if(p.Stale) return new(r.Seq,"unknown","stale_baseline");
        if(p.Replaced) return new(r.Seq,"unknown","loot_life_changed");
        if(s.Dead || s.LinkRecovering || before.Map!=s.Map && a.Op!=Op.Hearth)
            return new(r.Seq,"unknown",p.Loot?"loot_invalidated":"observation_invalidated");
        if(p.Loot) return ReadLoot(p,s);
        bool late=s.Time>p.Until;
        bool correctable=p.Key.Kind is Op.Sell or Op.Claim;
        if(late && (!correctable || s.Time>p.Until+LootEvidence.LateWindow))
            return new(r.Seq,"unknown","expired");
        if(p.Key.Kind==Op.Cast && signals!=null && Signal(p,signals) is {} hit) return hit;
        string? proof=Physical(a,before,s)??ServiceEvidence.Read(before,s,a);
        if(proof=="rewarded" && a is {Op:Op.Claim,Item:>0} &&
            (p.Contested || !(s.ItemUnits(a.Item)>=p.ItemThreshold))) proof="journal_rewarded";
        if(proof!=null)
        {
            bool indirect=ServiceEvidence.Indirect(proof);
            return new(r.Seq,indirect?"partial":"confirmed",proof,Final:!indirect,Late:late);
        }
        return late && p.Last==null?new(r.Seq,"unknown","expired",Final:false):null;
    }

    private Resolution? ReadLoot(Pending p,Snapshot s)
    {
        var r=p.Receipt;
        var a=r.Command;
        bool competing=pending.Any(other=>other!=p && !other.Replaced && !other.Stale && other.Eligible(s) &&
            (LootEvidence.Competing(other.Receipt.Command.Op) || other.Loot && other.Key!=p.Key &&
                !(s.Ui.Pane==Pane.Loot && s.Ui.LootId==a.Id)));
        if(competing) return new(r.Seq,"unknown","ambiguous_loot");
        var proof=LootEvidence.Outcome(p.Before,s,a,p.LootReadbackAt,p.Last?.Result=="partial");
        bool late=s.Time>p.Until;
        return proof switch
        {
            null=>null,
            "loot_open"=>new(r.Seq,"opened",proof,Late:late),
            "loot_partial"=>new(r.Seq,"partial",proof,Final:false,Late:late),
            "loot_received"=>new(r.Seq,"confirmed",proof,Late:late),
            "loot_empty"=>new(r.Seq,"empty",proof),
            "expired" or "loot_no_capacity"=>p.Last==null?new(r.Seq,"unknown",proof,Final:false):null,
            _=>new(r.Seq,"unknown",proof)
        };
    }

    private static Resolution? Signal(Pending p,List<SpellSignal> signals)
    {
        var r=p.Receipt;
        var a=r.Command;
        if(a.Spell<=0) return null;
        var signal=signals.FirstOrDefault(e=>e.Rank==a.Spell &&
            (e.Target==p.Key.Target || e is {Target:null,Kind:"interrupted"}) &&
            e.Kind is "heal" or "aura" or "damage" or "immune" or "resisted" or "interrupted");
        if(signal==null) return null;
        signals.Remove(signal);
        var failure=signal.Kind switch
        {
            "immune"=>Failure.Immune,"resisted"=>Failure.Resisted,
            "interrupted"=>Failure.Interrupted,_=>Failure.None
        };
        return new(r.Seq,DecisionV2.Resolve("ready",true,true,true,failure),"combat_log_"+signal.Kind);
    }

    private static string? Physical(ActionPlan a,Snapshot before,Snapshot s)=>a.Op switch
    {
        Op.Heal or Op.Cast=>Aura(a,before,s),
        Op.Melee when !before.AutoAttacking && s.AutoAttacking && s.Target==a.Id && a.Id!=0 &&
            s.Units.Any(u=>u.Id==a.Id && !u.Dead)=>"auto_attack_started",
        Op.Focus when before.Target!=a.Id && s.Target==a.Id && a.Id!=0=>"target_changed",
        Op.Accept when a.Quest>0 && before.Status(a.Quest)==Stage.Absent &&
            s.Status(a.Quest) is Stage.Active or Stage.Ready=>"journal_added",
        Op.Walk or Op.Kite or Op.Escape or Op.CloseRange when a.Point is Point goal &&
            before.Pos.Distance(goal)-s.Pos.Distance(goal)>.5f=>"progress_yd",
        Op.Potion when before.Medicine is { } stock && s.Medicine is { } now &&
            stock.Potion==a.Item && now.Potion==a.Item && now.Potions<stock.Potions=>"potion_used",
        Op.Bandage when before.Medicine is {RecentlyTreated:false} && s.Medicine is {RecentlyTreated:true}=>"bandage_applied",
        Op.OpenAid when before.Medicine is {Open:false} && s.Medicine is {Open:true}=>"first_aid_open",
        Op.CloseAid when before.Medicine is {Open:true} && s.Medicine is {Open:false}=>"first_aid_closed",
        Op.MakeBandage when before.Medicine is { } source && s.Medicine is { } product &&
            source.Recipe==a.Item && product.Recipe==a.Item && product.Owned>source.Owned=>"bandage_made",
        Op.Drink when before.Bag?.Drinking==false && s.Bag?.Drinking==true=>"drinking",
        Op.Eat when before.Bag?.Eating==false && s.Bag?.Eating==true=>"eating",
        Op.Halt when before.Moving && !s.Moving=>"halted",
        Op.Mount when before.Travel is {Mounted:false} mount && mount.MountSpell==a.Spell &&
            s.Travel is {Mounted:true}=>"mounted",
        Op.TravelForm when before.Travel?.Form==false && s.Travel is {Form:true} form &&
            form.ActiveForm==a.Spell=>"travel_form",
        Op.Dismount when before.Travel is {Active:true} && s.Travel is {Active:false,Summoning:false}=>"dismounted",
        Op.Hearth when before.Bag is {CanHearth:true,Bind.Length:>1} bag && s.Bag is {CanHearth:false} dest &&
            dest.Area==bag.Bind && (s.Map!=before.Map || bag.Area!=dest.Area)=>"hearth_arrived",
        Op.Fish when before.Fishing is {Bobber:0} pole && pole.Spell==a.Spell &&
            s.Fishing is {Bobber:>0}=>"bobber_created",
        _=>DialogEffect(a,before,s)
    };

    private static string? DialogEffect(ActionPlan a,Snapshot before,Snapshot s)=>a.Op switch
    {
        Op.OpenKitchen when before.Camp?.Kitchen?.Open==false && s.Camp?.Kitchen?.Open==true=>"kitchen_open",
        Op.CloseKitchen when before.Camp?.Kitchen?.Open==true && s.Camp?.Kitchen?.Open==false=>"kitchen_closed",
        Op.OpenFlight when before.Travel?.Taxi is {Open:false} desk && desk.Master==a.Id &&
            s.Travel?.Taxi is {Open:true} open && open.Master==a.Id=>"flight_open",
        Op.CloseFlight when before.Travel?.Taxi is {Open:true} desk && desk.Master==a.Id &&
            s.Travel?.Taxi is {Open:false}=>"flight_closed",
        Op.SelectOffer when before.Ui.Offers?.Contains(a.Quest)==true && s.Ui.Pane==Pane.Offer &&
            s.Ui.Quest==a.Quest=>"offer_open",
        Op.SelectTurnIn when before.Ui.TurnIns?.Contains(a.Quest)==true && s.Ui.Pane is Pane.Progress or Pane.Reward &&
            s.Ui.Quest==a.Quest=>"turn_in_open",
        Op.Continue when before.Ui.Pane==Pane.Progress && before.Ui.Quest==a.Quest &&
            s.Ui.Pane==Pane.Reward && s.Ui.Quest==a.Quest=>"reward_open",
        Op.LeaveLoot when before.Ui.Pane==Pane.Loot && before.Ui.LootId==a.Id && s.Ui.Pane==Pane.None=>"loot_closed",
        Op.Close or Op.LeaveService when before.Ui.Pane!=Pane.None && s.Ui.Pane==Pane.None=>"dialog_closed",
        _=>null
    };
    private static string? Aura(ActionPlan a,Snapshot before,Snapshot now)
    {
        var skill=before.Vitals?.Skills.FirstOrDefault(k=>k.Rank==a.Spell);
        var old=before.Units.FirstOrDefault(u=>u.Id==a.Id);
        var next=now.Units.FirstOrDefault(u=>u.Id==a.Id);
        return skill?.Base switch
        {
            774 when before.Vitals?.Hot==false && now.Vitals?.Hot==true=>"hot_applied",
            467 when before.Vitals?.Thorns==false && now.Vitals?.Thorns==true=>"thorns_applied",
            1126 when before.Vitals?.Mark==false && now.Vitals?.Mark==true=>"mark_applied",
            339 when old?.Rooted==false && next?.Rooted==true=>"root_applied",
            8921 when old?.Dotted==false && next?.Dotted==true=>"dot_applied",
            _=>null
        };
    }
}

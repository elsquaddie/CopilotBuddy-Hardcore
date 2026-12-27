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

internal sealed record Resolution(long Seq,string Result,string Evidence);

// The adapter sees the live snapshot just before dispatch. Player must keep
// the original quote instead of treating the first readback as its baseline.
internal static class ServiceEvidence
{
    internal const double CraftSeconds=8,MealSeconds=17;

    internal static int Count(Snapshot s,ActionPlan a)=>a.Op==Op.StockWater ? s.Bag?.Water??-1 :
        s.Camp?.Kitchen?.Dishes.FirstOrDefault(d=>d.Item==a.Spell)?.Needs?
            .FirstOrDefault(n=>n.Item==a.Item)?.Owned??-1;

    internal static string? Read(Snapshot before,Snapshot now,ActionPlan a)
    {
        if(now.Dead || before.Map!=now.Map || before.Camp is not {} old || now.Camp is not {} town)
            return null;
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
            Op.BuyBag when a.Pouch is {Owned:0} buy && old.Pouch==buy && cost==buy.Price &&
                town.Pouch is {Owned:1} bought && bought.Item==buy.Item=>"bag_paid",
            Op.EquipBag when a.Pouch is { } fit && old.Pouch==fit && cost==0 &&
                town.Pouch?.EquippedFrom(fit)==true=>"bag_equipped",
            Op.Equip when before.Bag?.Wear is {Slot:>0} u && a.Item==u.Item && u.Old!=u.Item &&
                before.Bag.Equipped?.ElementAtOrDefault(u.Slot-1)==u.Old &&
                now.Bag?.Equipped?.ElementAtOrDefault(u.Slot-1)==u.Item=>"gear_equipped",
            Op.BuyRecipe when a.Book is {Owned:false} buy && cost==buy.Price &&
                old.Recipes?.Contains(buy)==true && town.Recipes?.Any(b=>b.Item==buy.Item &&
                    b.Spell==buy.Spell && b.Owned)==true=>"recipe_paid",
            Op.StudyRecipe when a.Book is {Owned:true,Known:false} used &&
                old.Recipes?.Contains(used)==true && town.Recipes?.Any(b=>b.Item==used.Item &&
                    b.Spell==used.Spell && b.Known && !b.Owned)==true=>"recipe_known",
            Op.Learn when a.Training is {} lesson && old.Lessons.Contains(lesson) &&
                cost==lesson.Price=>LessonReadback(old,town,now.Ui.Pane,a.Id,lesson),
            Op.ConfirmHome when before.Bag is {BindPrompt:true} prior &&
                now.Bag is {BindPrompt:false,Bind.Length:>1} bag && bag.Bind!=prior.Bind &&
                bag.Bind==bag.Area && town.Shops.Any(x=>x.Id==a.Id && x.Inn && x.Reach)=>"home_changed",
            Op.Cook when town.Kitchen?.Dishes.FirstOrDefault(d=>d.Item==a.Item)?.Owned >
                old.Kitchen?.Dishes.FirstOrDefault(d=>d.Item==a.Item)?.Owned=>"product_increased",
            Op.EatBuff when old.Kitchen is {Fed:false,Count:>0} meal && meal.Food==a.Item &&
                town.Kitchen is {Fed:true} fed && (fed.Food==meal.Food ? fed.Count==meal.Count-1 :
                    meal.Count==1 && fed.Food==0 && fed.Count==0)=>"fed_after_portion",
            _=>null
        };
    }

    private static bool Stocked(Snapshot before,Snapshot now,ActionPlan a,WaterPack pack)
    {
        int count=Count(before,a);
        return count>=0 && pack.Item==a.Item && Count(now,a)==count+pack.Quantity &&
            (a.Op!=Op.StockWater || count+pack.Quantity<=WaterPack.Target);
    }

    private static string? LessonReadback(CampFrame old,CampFrame town,Pane pane,ulong owner,Lesson lesson)
    {
        if(lesson.Trade!=0)
            return old.Skills?.Contains(lesson.Trade)==false && town.Skills?.Contains(lesson.Trade)==true
                ?"profession_learned":null;
        // Class token is a localized menu hash, not a spell ID. This proves
        // that the offer and payment changed, not that a given spell is ready.
        return pane==Pane.Trainer && town.Loaded &&
            town.Shops.Any(x=>x.Id==owner && x.Reach && x.Trainer && x.Trade==0) &&
            !town.Lessons.Any(x=>x.Token==lesson.Token)?"trainer_offer_removed":null;
    }
}

internal static class LootEvidence
{
    internal static bool Competing(Op op)=>op is Op.Claim or Op.Gather or Op.Learn or Op.Sell or
        Op.BuyBag or Op.Cook or Op.Equip or Op.MakeRoom or Op.StockWater or Op.StockReagent or
        Op.BuyRecipe or Op.MergeWater or Op.MakeBandage or Op.Reel;
    internal static bool Owned(Snapshot before,ActionPlan a)=>a.Id!=0 &&
        before.Units.Any(u=>u.Id==a.Id && u.Dead && u.OwnLoot) &&
        (a.Op==Op.Interact && before.Ui.Pane==Pane.None ||
         a.Op==Op.TakeLoot && before.Ui.Pane==Pane.Loot && before.Ui.LootId==a.Id);

    internal static bool Empty(Snapshot now,ActionPlan a)=>now.Ui.Pane==Pane.None &&
        now.Units.Any(u=>u.Id==a.Id && u.Dead && !u.OwnLoot && u.Exhausted);

    internal static string? Read(Snapshot before,Snapshot now,ActionPlan a)
    {
        if(before.Map!=now.Map || now.Dead || now.LinkRecovering ||
            now.Units.Any(u=>u.Id==a.Id && !u.Dead) ||
            now.Ui.Pane==Pane.Loot && now.Ui.LootId!=a.Id) return "loot_invalidated";
        bool open=now.Ui.Pane==Pane.Loot;
        if(a.Op==Op.Interact && open) return "loot_open";
        int entry=before.Units.First(u=>u.Id==a.Id).Entry;
        bool credit=before.Work?.Any(w=>w.Item>0 && w.Creatures.Contains(entry) &&
            now.Work?.Any(x=>x.Quest==w.Quest && x.Item==w.Item && x.Current>w.Current)==true)==true;
        bool gain=credit || now.Camp?.Coins>before.Camp?.Coins || now.BagUnits>before.BagUnits ||
            now.Bag?.Water>before.Bag?.Water || now.Slots>=0 && now.Slots<before.Slots;
        if(gain) return open || now.Units.Any(u=>u.Id==a.Id && u.OwnLoot)?"loot_partial":"loot_received";
        return null;
    }
}

internal sealed class EffectLedger
{
    private sealed record Pending(Receipt Receipt,Snapshot Before,double Until);
    private readonly List<Pending> pending=[];
    private long ambiguousThrough=-1;
    public void Start(Receipt r,Snapshot before)
    {
        if(DecisionV2.Outcome(r)!="pending") return;
        if(LootEvidence.Competing(r.Command.Op) && pending.Count>0)
            ambiguousThrough=Math.Max(ambiguousThrough,pending[^1].Receipt.Seq);
        // Passive readback horizon follows the existing action windows. This
        // never delays dispatch or makes a command eligible for a retry.
        double window=r.Command.Op switch
        {
            Op.Cook or Op.MakeBandage=>ServiceEvidence.CraftSeconds,
            Op.EatBuff=>ServiceEvidence.MealSeconds,
            Op.Cast or Op.Heal or Op.Stomp=>3+
                (before.Vitals?.Skills.FirstOrDefault(k=>k.Rank==r.Command.Spell)?.CastMs??0)/1000d,
            _=>3
        };
        pending.Add(new(r,before,r.At+window));
    }
    public IEnumerable<Resolution> End(string reason)
    {
        var rows=pending.Select(p=>new Resolution(p.Receipt.Seq,reason,"ended_before_readback")).ToArray();
        pending.Clear();
        return rows;
    }
    public IEnumerable<Resolution> Observe(Snapshot s)
    {
        if(pending.Count==0) yield break;
        // Each combat signal can settle at most one command.
        var signals=s.Signals?.ToList()??[];
        // A single observed payment or inventory transition also has only
        // one owner. Resolve overlaps now so the next identical snapshot
        // cannot confirm a second copy of the same operation.
        bool serviceUsed=false,haltUsed=false;
        int lootCount=pending.Count(p=>LootEvidence.Owned(p.Before,p.Receipt.Command));
        foreach(var item in pending.ToArray())
        {
            var r=item.Receipt;
            if(s.Seq<=item.Before.Seq || s.Time<=r.At) continue;
            Resolution? outcome;
            if(s.Time>item.Until)
                outcome=s.Time<=item.Until+.75 && item.Before.Map==s.Map && !s.Dead && !s.LinkRecovering &&
                    lootCount==1 && r.Seq>ambiguousThrough && LootEvidence.Owned(item.Before,r.Command) &&
                    LootEvidence.Empty(s,r.Command)?new(r.Seq,"empty","loot_empty"):new(r.Seq,"unknown","expired");
            else if(LootEvidence.Owned(item.Before,r.Command))
            {
                string? proof=LootEvidence.Read(item.Before,s,r.Command);
                if(lootCount>1 || r.Seq<=ambiguousThrough) outcome=new(r.Seq,"unknown","ambiguous_loot");
                else if(proof==null) continue;
                else outcome=new(r.Seq,proof switch {
                    "loot_open"=>"opened","loot_partial"=>"partial","loot_received"=>"confirmed",_=>"unknown"},proof);
            }
            else outcome=Read(item,s,signals,ref serviceUsed);
            if(outcome?.Evidence=="halted")
            {
                if(haltUsed) outcome=new(r.Seq,"unknown","same_stop");
                haltUsed=true;
            }
            if(outcome==null) continue;
            pending.Remove(item);
            yield return outcome;
        }
    }
    private static Resolution? Read(Pending p,Snapshot s,List<SpellSignal> signals,ref bool serviceUsed)
    {
        var r=p.Receipt;
        var a=r.Command;
        var before=p.Before;
        if(a.Spell>0 && a.Op is Op.Heal or Op.Cast or Op.Stomp)
        {
            ulong target=a.Op is Op.Heal or Op.Stomp?0:a.Id;
            var signal=signals.FirstOrDefault(e=>e.Rank==a.Spell &&
                (e.Target==target || e is {Target:null,Kind:"interrupted"}));
            if(signal!=null)
            {
                signals.Remove(signal);
                var failure=signal.Kind switch {
                    "immune"=>Failure.Immune,"resisted"=>Failure.Resisted,"interrupted"=>Failure.Interrupted,_=>Failure.None};
                return new(r.Seq,DecisionV2.Resolve("ready",true,true,signal.Kind is "heal" or "aura" or "damage",failure),
                    "combat_log_"+signal.Kind);
            }
        }
        string? proof=a.Op switch
        {
            Op.Heal or Op.Cast=>Aura(a,before,s),
            Op.Focus when before.Target!=a.Id && s.Target==a.Id=>"target_changed",
            Op.Accept when before.Status(a.Quest)==Stage.Absent && s.Status(a.Quest) is Stage.Active or Stage.Ready=>"journal_added",
            Op.Claim when before.Status(a.Quest) is Stage.Active or Stage.Ready && s.Status(a.Quest)==Stage.Rewarded=>"rewarded",
            Op.Walk or Op.Kite or Op.Escape or Op.CloseRange when a.Point is Point goal && before.Map==s.Map &&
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
            _=>null
        };
        if(proof!=null) return new(r.Seq,"confirmed",proof);
        if(ServiceEvidence.Read(before,s,a) is not {} service) return null;
        if(serviceUsed) return new(r.Seq,"unknown","ambiguous_service_readback");
        serviceUsed=true;
        return new(r.Seq,"confirmed",service);
    }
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

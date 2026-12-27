// Observations are independent of which policy requested the action. In particular,
// one acquired item can advance several objectives without being paid out twice.
internal sealed record ProgressDelta(string Kind,int Quest,int Item,string Objective,long From,long To,string Quality)
{
    internal long Units=>To-From;
    // Item sources may be removed as soon as the required stack is complete.
    // Creature-only counters, on the other hand, need their target set for identity.
    internal static string Key(QuestPart part)=>part.Item>0?$"{part.Quest}/{part.Item}/{part.Need}":
        string.Join('/',part.Quest,part.Item,string.Join(',',part.Creatures.Order()),
            string.Join(',',part.Objects.Order()),part.Need);

    internal static ProgressDelta[] Between(Snapshot? previous,Snapshot current)
    {
        if(previous==null || current.Seq<=previous.Seq || current.Time<previous.Time ||
            previous.LinkRecovering || current.LinkRecovering) return [];
        var changes=new List<ProgressDelta>();
        string certainty=current.Time-previous.Time>.75 || current.Map!=previous.Map ? "gap" : "observed";
        if(previous.Work!=null && current.Work!=null)
        {
            foreach(var part in current.Work)
            {
                if(part.Current<0 || part.Current>part.Need || part.Quest<=0) continue;
                // Rows may be reordered or disappear at hand-in. An absent row is not zero.
                if(previous.Work.Any(x=>x.Quest==part.Quest && x.Item==part.Item && x.Current==part.Current &&
                    x.Need==part.Need && (part.Item>0 || x.Creatures.AsSpan().SequenceEqual(part.Creatures) &&
                        x.Objects.AsSpan().SequenceEqual(part.Objects)))) continue;
                var old=previous.Work.FirstOrDefault(x=>x.Quest==part.Quest && x.Item==part.Item && Key(x)==Key(part));
                if(old==null || old.Current==part.Current || old.Current<0 || old.Current>old.Need) continue;
                var key=Key(part);
                if(previous.Work.Count(x=>Key(x)==key)!=1 || current.Work.Count(x=>Key(x)==key)!=1) continue;
                changes.Add(new("work",part.Quest,part.Item,key,old.Current,part.Current,certainty));
            }
        }
        if(previous.Journal!=null && current.Journal!=null)
        {
            foreach(var id in previous.Journal.Concat(current.Journal).Select(x=>x.Id).Distinct())
            {
                var from=previous.Status(id);
                var to=current.Status(id);
                if(id>0 && from!=to && from!=Stage.Unknown && to!=Stage.Unknown)
                    changes.Add(new("journal",id,0,$"{from}->{to}",(int)from,(int)to,certainty));
            }
        }
        if(previous.Xp is {} xp && current.Xp is {} next)
        {
            long end=current.Level==previous.Level?next:
                current.Level==previous.Level+1 && previous.NextXp is {} cap && cap>=xp?(long)cap+next:-1;
            if(end>xp) changes.Add(new("xp",0,0,"level-"+previous.Level,xp,end,certainty));
        }
        return changes.ToArray();
    }
}

internal static class InventoryEvidence
{
    internal static Dictionary<int,int>? Counts(string? slots,int? units)
    {
        if(slots==null || units is null or <0) return null;
        var result=new Dictionary<int,int>();
        if(slots.Length==0) return units==0?result:null;
        long sum=0;
        foreach(var pair in slots.Split(','))
        {
            int split=pair.IndexOf(':');
            if(split<=0 || !int.TryParse(pair.AsSpan(0,split),out int id) || id<=0 ||
                !int.TryParse(pair.AsSpan(split+1),out int n) || n<=0 || (sum+=n)>units) return null;
            result[id]=result.GetValueOrDefault(id)+n;
        }
        return sum==units?result:null;
    }
    // Same UTF-8 bytes and delimiter as GetTrainerServiceInfo in the bridge.
    internal static int Token(string name,string? rank)
    {
        long token=0;
        foreach(byte b in System.Text.Encoding.UTF8.GetBytes(name+" "+rank))
            token=(token*131+b)%2147483629;
        return (int)token;
    }
}

internal sealed class CombatEvidence(Snapshot start)
{
    private Snapshot previous=start;
    private bool reset,missing,dropped,uncounted,damage,healing;
    internal static int HealthDelta(Snapshot a,Snapshot b)=>
        a.HealthPoints is {} x && b.HealthPoints is {} y?y-x:b.Hp-a.Hp;
    internal void Observe(Snapshot current)
    {
        var old=previous;
        previous=current;
        dropped|=current.LostSignals!=old.LostSignals || current.Time-old.Time>1.5 ||
            current.LinkRecovering || current.Map!=old.Map;
        if(old.CombatTotals is not {} a || current.CombatTotals is not {} b)
        {
            missing=true;
            return;
        }
        reset|=b.DamageEvents<a.DamageEvents || b.HealEvents<a.HealEvents ||
            b.Damage<a.Damage || b.SelfHealing<a.SelfHealing;
        var hp=HealthDelta(old,current);
        bool hit=b.DamageEvents>a.DamageEvents && b.Damage>a.Damage;
        bool heal=b.HealEvents>a.HealEvents && b.SelfHealing>a.SelfHealing;
        damage|=hit;
        healing|=heal;
        uncounted|=hp<0 && !hit || hp>0 && !heal;
    }
    internal string Quality=>dropped?"gap":reset?"reset":missing?"unavailable":
        uncounted?"hp-only":!damage?"no-damage-events":healing?"mixed":"damage";
}

internal static class CommandMatch
{
    // The full event remains on the telemetry writer. The worker needs only
    // the issued command and its identity on the next observation.
    internal static Snapshot ForWorker(Snapshot frame)
    {
        if(frame.Last is not {} r) return frame;
        var command=r.Command with {TaskEvents=null,LifeEvents=null,Progress=null,Episode=null};
        return frame with {Last=r with {Command=command}};
    }

    // Do not use object/array identity after a pipe round-trip.
    internal static bool Same(ActionPlan a,ActionPlan b)=>a.Op==b.Op && a.Id==b.Id &&
        a.Spell==b.Spell && a.Item==b.Item && a.Quest==b.Quest && a.Reward==b.Reward &&
        a.Point==b.Point && a.GuardedSource==b.GuardedSource && a.LootGuard==b.LootGuard &&
        a.Pack==b.Pack && a.Sale==b.Sale && a.Training==b.Training && a.Book==b.Book &&
        a.Node==b.Node && a.Course==b.Course && a.Pouch==b.Pouch && a.Merge==b.Merge &&
        a.JumpExit==b.JumpExit && a.Identity==b.Identity && a.Trade==b.Trade;

    internal static bool Matches(string session,Snapshot frame,Answer reply,string? effect)
    {
        if(reply.Run!=null && reply.Run!=session || reply.Seq>=frame.Seq) return false;
        // The adapter deliberately preserves the preceding Last on these four operations.
        if(reply.Action.Op is Op.Wait or Op.Halt or Op.Stop or Op.Done) return true;
        if(frame.Last is not {} r) return reply.PlayerBuild==null && reply.Run==null;
        return reply.Seq==r.Seq && Same(reply.Action,r.Command) && (effect==null || effect==r.Effect);
    }
}

// Final output proposals (including travel or defense replacements), scoped to one
// Director. Late service receipts can still suppress payment. Replaying an earlier
// attack, cast or navigation receipt would instead alter a newer tactical decision.
internal sealed class ProposalWindow
{
    private readonly Dictionary<long,ActionPlan> plans=[];
    private readonly Queue<long> order=[];
    internal ActionPlan Keep(long seq,ActionPlan final)
    {
        if(plans.TryAdd(seq,final))
        {
            order.Enqueue(seq);
            if(order.Count>64) plans.Remove(order.Dequeue());
        }
        else plans[seq]=final;
        return final;
    }
    internal bool Accept(Receipt receipt,long latest)
    {
        if(receipt.Seq>latest || !plans.TryGetValue(receipt.Seq,out var proposal) ||
            !CommandMatch.Same(proposal,receipt.Command)) return false;
        plans.Remove(receipt.Seq);
        return receipt.Seq==latest || receipt.Issued && proposal.Op is
            Op.Claim or Op.Accept or Op.StockWater or Op.StockReagent or Op.BuyBag or Op.BuyRecipe or
            Op.Sell or Op.Learn or Op.StudySkill;
    }
}

// The executor keeps the original quote, never a timeout-based permission to pay again.
// A journal change proves a hand-in, not the origin of an inventory increase.
// Older snapshots have no quoted stack size. They can prove a single, isolated
// positive change, never a split of one increase between two unknown quantities.
internal static class RewardSelection
{
    internal static Choice? Selected(Dialog ui,ActionPlan a)
    {
        if(ui.Pane!=Pane.Reward || ui.Quest!=a.Quest || a.Item<=0 || a.Reward<=0 ||
            a.Reward>ui.Rewards || ui.Choices==null) return null;
        Choice? selected=null;
        foreach(var option in ui.Choices)
        {
            if(option.Index!=a.Reward) continue;
            if(selected!=null || !option.Usable || option.Item!=a.Item || option.Quantity<=0) return null;
            selected=option;
        }
        return selected;
    }
    internal static bool Stable(Dialog sent,Dialog fresh,ActionPlan a)=>
        sent.Rewards==fresh.Rewards && (sent.Rewards==0
            ? a.Reward==0 && a.Item==0 && sent.Pane==Pane.Reward && fresh.Pane==Pane.Reward &&
                sent.Quest==a.Quest && fresh.Quest==a.Quest
            : Selected(sent,a) is {} before && Selected(fresh,a) is {} live && before.Quantity==live.Quantity);

    internal static bool MayDeliver(Snapshot before,ActionPlan order,int item)=>order.Op switch
    {
        Op.Claim or Op.StockWater or Op.StockReagent or Op.BuyRecipe or Op.BuyBag or Op.Cook or
            Op.MakeBandage=>order.Item==item,
        Op.Interact=>LootEvidence.Owned(before,order),
        // Controls uses LootSlot for a selected item and LootAll otherwise.
        // Unknown links and old recordings cannot exclude a competing stack.
        Op.TakeLoot when order.Item>0=>order.Item==item,
        Op.TakeLoot=>before.Ui.LootItems is not {Length:>0} known || before.Ui.LootSlots!=known.Length ||
            known.Any(id=>id<=0 || id==item),
        Op.Gather or Op.HarvestTrade or Op.Reel=>true,
        _=>false
    };
}

// Hold overlapping orders until their receipts can be distinguished.
internal sealed class PendingPayments
{
    private sealed record Quote(Snapshot before,ActionPlan order)
    {
        internal bool Contested;
    }
    private readonly Dictionary<(Op,ulong),Quote> waiting=[];
    private static (Op,ulong)? Key(ActionPlan a)=>a.Op switch
    {
        Op.Claim=>(a.Op,(ulong)a.Quest),
        Op.Learn when a.Training is {Trade:>0} trade=>(a.Op,(1UL<<32)+(uint)trade.Trade),
        Op.Learn=>(a.Op,0UL),
        Op.StudySkill=>(a.Op,(ulong)(a.Course?.Skill??0)),
        Op.Sell=>(a.Op,a.Sale?.Guid??0),
        Op.StockWater or Op.BuyBag=>(a.Op,0UL),
        Op.StockReagent or Op.BuyRecipe=>(a.Op,(ulong)a.Item),
        Op.TakeFlight=>(a.Op,(ulong)a.Node),
        _=>null
    };
    internal bool Blocked(Snapshot current,ActionPlan order)
    {
        if(current.InventoryTracked && current.ItemCounts==null &&
            (order.Op is Op.StockWater or Op.StockReagent || order is {Op:Op.Claim,Item:>0})) return true;
        if(waiting.Count==0) return false;
        if(!current.Dead && !current.Combat && !current.LinkRecovering)
        {
            // A single balance transition must never release two outstanding quotes.
            foreach(var (key,op) in waiting)
            {
                if(op.Contested || current.Seq<=op.before.Seq || current.Time<op.before.Time ||
                    !ServiceEvidence.Confirmed(op.before,current,op.order)) continue;
                waiting.Remove(key);
            }
        }
        if(Key(order) is not {} next) return false;
        if(waiting.ContainsKey(next) || waiting.Count>=64) return true;
        foreach(var prior in waiting.Values)
        {
            if(prior.order is {Op:Op.Claim,Item:>0} old && RewardSelection.MayDeliver(current,order,old.Item) ||
                order is {Op:Op.Claim,Item:>0} && RewardSelection.MayDeliver(prior.before,prior.order,order.Item))
                return true;
        }
        return next.Item1!=Op.Claim && waiting.Values.Any(x=>x.order.Op!=Op.Claim &&
            Balance(x.before)==Balance(current) && Amount(x.order)==Amount(order));
    }
    private static int? Balance(Snapshot s)=>s.Camp?.Coins??s.Local?.Coins;
    private static long? Amount(ActionPlan a)=>a.Op switch
    {
        Op.Sell=>-(long?)a.Sale?.Price*a.Sale?.Count,
        Op.TakeFlight=>a.Item,
        _=>a.Pack?.Price??a.Training?.Price??a.Pouch?.Price??a.Book?.Price??a.Course?.Cost
    };
    internal void Sent(Snapshot before,Receipt r)
    {
        if(!r.Issued) return;
        foreach(var prior in waiting.Values)
            if(prior.order is {Op:Op.Claim,Item:>0} old && RewardSelection.MayDeliver(before,r.Command,old.Item))
                prior.Contested=true;
        if(Key(r.Command) is {} key)
            waiting.TryAdd(key,new(before with {Units=[],ForecastPositions=null,Sources=null,Resources=null,Last=null},r.Command));
    }
}

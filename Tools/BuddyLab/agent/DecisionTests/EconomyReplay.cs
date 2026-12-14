using System.Text.Json;

// Read only dispatch rows. Last can survive across frames, and an open and
// its optional LootAll are two commands but only one possible acquisition.
internal static class EconomyReplay
{
    public static void Run(string[] paths)
    {
        if(paths.Length==0) throw new ArgumentException("Expected field archives");
        var report=new Report();
        int input=0;
        foreach(string path in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var run=new Session(report,++input);
            int row=0;
            foreach(string line in File.ReadLines(path))
            {
                using var doc=JsonDocument.Parse(line);
                run.Observe(++row,doc.RootElement);
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(report.Summary(input)));
    }

    private enum Kind { Body, Cache, Sell, Equip, StockWater, Drink, BuyBag, EquipBag }
    private sealed class Count
    {
        public int issued {get;set;}
        public int confirmed {get;set;}
        public int unconfirmed=>issued-confirmed;
        public int missingBaseline {get;set;}
    }

    private sealed class Report
    {
        public readonly Dictionary<Kind,Count> counts=Enum.GetValues<Kind>().ToDictionary(k=>k,_=>new Count());
        public readonly Dictionary<string,int> legacy=[];
        public int frames,coins,water,equipped,pouch,cacheFrames,unmatched,notIssued,questGather,unclassified;
        public int lootAll,linked,ambiguous,slotsOnly,withCoins,withGain,greenBlue,capacity;
        public long earned,waterCost,bagCost,portions;
        public object? bodyExample,bagExample;

        public object Summary(int files)=>new {
            files,frames,coverage=new {coins,water,equipped,pouch,cacheFrames},
            dispatch=new {legacyEffectsWithoutReceipt=legacy,notIssued,unmatched,questGather,unclassified,
                lootAll,linked,ambiguous},
            episodes=counts,
            changes=new {slotsOnly,withCoins,withGain,greenBlue,earned,portions,waterCost,bagCost,capacity},
            bodyExample,bagExample
        };

        public void Confirm(int input,int row,Attempt p,Snapshot s)
        {
            counts[p.Kind].confirmed++;
            var a=p.Command;
            var example=new {input,opened=p.Row,loot=p.LootRow,confirmed=row};
            switch(p.Kind)
            {
                case Kind.Body:
                case Kind.Cache:
                    if(p.Before.Camp?.Coins>=0 && s.Camp?.Coins>p.Before.Camp.Coins) withCoins++;
                    else slotsOnly++;
                    if(p.Kind==Kind.Body && p.LootRow!=null) bodyExample??=example;
                    break;
                case Kind.Sell:
                    earned+=(long)a.Sale!.Count*a.Sale.Price;
                    if(a.Sale.Quality is 2 or 3) greenBlue++;
                    break;
                case Kind.Equip:
                    if(p.Before.Bag!.Wear!.Gain>0) withGain++;
                    break;
                case Kind.StockWater:
                    portions+=a.Pack!.Quantity;
                    waterCost+=a.Pack.Price;
                    break;
                case Kind.BuyBag: bagCost+=a.Pouch!.Price; break;
                case Kind.EquipBag:
                    capacity+=a.Pouch!.Capacity;
                    bagExample??=new {input,issued=p.Row,confirmed=row,addedSlots=a.Pouch.Capacity};
                    break;
            }
        }
    }

    private sealed record Attempt(int Row,Kind Kind,Snapshot Before,ActionPlan Command,double At,int? LootRow=null);

    private sealed class Session(Report report,int input)
    {
        private Snapshot? previous;
        private (string Session,string Pid,string Host) episode;
        private long lastDispatch=-1;
        private Attempt? pending;

        public void Observe(int row,JsonElement root)
        {
            var frame=root.GetProperty("frame");
            var s=frame.Deserialize<Snapshot>() ??
                throw new InvalidDataException($"Missing snapshot in input {input}, row {row}");
            // Older snapshots can omit telemetry. Deserializer defaults are not observations.
            if(!frame.TryGetProperty("Slots",out _)) s=s with {Slots=-1};
            if(s.Bag!=null && !frame.GetProperty("Bag").TryGetProperty("Chest",out _))
                s=s with {Bag=s.Bag with {Chest=-1}};
            if(s.Camp!=null && !frame.GetProperty("Camp").TryGetProperty("Coins",out _))
                s=s with {Camp=s.Camp with {Coins=-1}};
            CountCoverage(s);
            string Key(string name)=>root.TryGetProperty(name,out var v)?v.ToString():"";
            var id=(Key("session"),Key("pid"),Key("hostStarted"));
            if(episode!=id || previous is not { } old || old.Dead || old.Map!=s.Map ||
                old.Time>=s.Time || old.Seq>=s.Seq)
            {
                pending=null;
                lastDispatch=-1;
            }
            episode=id;
            previous=s;
            if(s.Dead || s.Combat) { pending=null; return; }

            // The frame is sampled before its own dispatch. Credit it to at most one older command.
            if(pending is { } p)
            {
                if(s.Time-p.At>(p.Kind==Kind.EquipBag?4:3)) pending=null;
                else if(s.Time>p.At && Changed(p,s))
                {
                    report.Confirm(input,row,p,s);
                    pending=null;
                }
            }

            string? effect=root.GetProperty("effect").GetString();
            if(effect is "claim" or "Learn" or "Cook" or "BuyRecipe" or "Eat" or "EatBuff" or
                "StudyRecipe" or "Hearth" or "end") pending=null;
            var answer=root.GetProperty("answer").Deserialize<Answer>();
            if(effect is not ("interact" or "loot" or "gather" or "Sell" or "Equip" or "Drink" or
                "StockWater" or "BuyBag" or "EquipBag"))
            {
                if(answer?.Action.Op is Op.TakeLoot or Op.Gather or Op.Sell or Op.Equip or Op.Drink or
                    Op.StockWater or Op.BuyBag or Op.EquipBag) report.notIssued++;
                return;
            }
            if(!frame.TryGetProperty("Last",out _))
            {
                report.legacy[effect]=report.legacy.GetValueOrDefault(effect)+1;
                pending=null;
                return;
            }
            if(answer==null || s.Last is not {Issued:true} r || r.Seq!=answer.Seq || r.Seq>=s.Seq ||
                r.Seq<=lastDispatch || r.At<s.Time || r.Effect!=effect || r.Command!=answer.Action)
            {
                report.unmatched++;
                pending=null;
                return;
            }
            lastDispatch=r.Seq;
            Dispatch(row,s,r);
        }

        private void CountCoverage(Snapshot s)
        {
            report.frames++;
            if(s.Camp?.Coins>=0) report.coins++;
            if(s.Bag?.Water>=0) report.water++;
            if(s.Bag?.Equipped is {Length:>=18}) report.equipped++;
            if(s.Camp?.Pouch!=null) report.pouch++;
            if(s.Resources?.Any(x=>x.Cache)==true) report.cacheFrames++;
        }

        private void Dispatch(int row,Snapshot s,Receipt receipt)
        {
            var a=receipt.Command;
            if(a.Op==Op.TakeLoot)
            {
                report.lootAll++;
                if(pending is {Kind:Kind.Body or Kind.Cache,LootRow:null} p && p.Command.Id==a.Id &&
                    s.Ui.Pane==Pane.Loot && s.Ui.LootId==a.Id)
                {
                    report.linked++;
                    pending=p with {LootRow=row,Before=s,At=receipt.At};
                }
                else pending=null;
                return;
            }
            var old=pending;
            pending=null;
            if(a.Op==Op.Gather && a.Quest!=0) { report.questGather++; return; }
            Kind? kind=a.Op switch {
                Op.Interact when a.Id!=0 && s.Ui.Pane==Pane.None &&
                    s.Units.Any(u=>u.Id==a.Id && u.Dead && u.OwnLoot && u.Reach)=>Kind.Body,
                Op.Gather when a.Id!=0 && s.Ui.Pane==Pane.None &&
                    s.Resources?.Any(x=>x.Id==a.Id && x.Cache && x.Reach)==true=>Kind.Cache,
                Op.Sell=>Kind.Sell,Op.Equip=>Kind.Equip,Op.StockWater=>Kind.StockWater,
                Op.Drink=>Kind.Drink,Op.BuyBag=>Kind.BuyBag,Op.EquipBag=>Kind.EquipBag,
                _=>null
            };
            if(kind==null) { report.unclassified++; return; }
            var count=report.counts[kind.Value];
            count.issued++;
            if(!Baseline(kind.Value,s,a)) { count.missingBaseline++; return; }
            // A new dispatch closes the previous episode. Two overlapping
            // pickups or repeated operations cannot share a delayed result.
            if(old!=null && (old.Kind==kind || old.Kind is Kind.Body or Kind.Cache &&
                kind is Kind.Body or Kind.Cache))
            {
                report.ambiguous++;
                return;
            }
            pending=new(row,kind.Value,s,a,receipt.At);
        }
    }

    private static int? Worn(Snapshot s,int slot)=>s.Bag?.Equipped is { } gear && slot>0 && slot<=gear.Length
        ? gear[slot-1] : slot==5?s.Bag?.Chest:null;

    private static bool Baseline(Kind kind,Snapshot s,ActionPlan a)=>kind switch {
        Kind.Body or Kind.Cache=>s.Slots>0 || s.Camp?.Coins>=0,
        Kind.Sell=>s.Ui.Pane==Pane.Merchant && s.Camp?.Coins>=0 && s.Slots>=0 &&
            a.Sale is {Guid:>0,Count:>0,Price:>0} sale && a.Item==sale.Item && s.Camp.Junk?.Contains(sale)==true,
        Kind.Equip=>s.Bag?.Wear is {Item:>0,Old:>=0} w && w.Item==a.Item && w.Old!=w.Item && Worn(s,w.Slot)==w.Old,
        Kind.StockWater=>s.Ui.Pane==Pane.Merchant && s.Bag?.Water>=0 &&
            a.Pack is {Quantity:>0,Price:>0} pack && pack.Item==a.Item && s.Camp?.Coins>=pack.Price &&
            s.Camp.Water?.Contains(pack)==true,
        Kind.Drink=>a.Item>0 && s.Bag is {Drinking:false,Water:>0} b && b.Drink==a.Item,
        Kind.BuyBag=>s.Ui.Pane==Pane.Merchant && a.Pouch is {Owned:0,Price:>0} buy &&
            buy.Item==a.Item && s.Camp?.Pouch==buy && s.Camp.Coins>=buy.Price,
        Kind.EquipBag=>a.Pouch is {Owned:>0,Capacity:>0,Equipped:0,EmptySlot:>=20 and <=23} fit &&
            fit.Item==a.Item && s.Camp?.Pouch==fit,
        _=>false
    };

    private static bool Changed(Attempt p,Snapshot s)
    {
        var b=p.Before;
        var a=p.Command;
        long? delta=b.Camp?.Coins>=0 && s.Camp?.Coins>=0?(long)s.Camp.Coins-b.Camp.Coins:null;
        return p.Kind switch {
            Kind.Body or Kind.Cache=>s.Ui.Pane!=Pane.Loot && delta is not <0 &&
                (s.Slots>=0 && s.Slots<b.Slots || delta>0) &&
                (p.Kind==Kind.Body ? !s.Units.Any(u=>u.Id==a.Id && u.OwnLoot)
                    : s.Resources?.Any(x=>x.Id==a.Id)==false),
            Kind.Sell=>a.Sale is { } sale && delta==(long)sale.Price*sale.Count &&
                s.Slots==b.Slots+1 && s.Camp?.Junk?.Any(j=>j.Guid==sale.Guid)==false,
            Kind.Equip=>Worn(s,b.Bag!.Wear!.Slot)==a.Item,
            Kind.StockWater=>delta==-a.Pack!.Price && s.Level==b.Level &&
                s.Bag?.Water==b.Bag!.Water+a.Pack.Quantity,
            Kind.Drink=>s.Level==b.Level && s.Bag is {Drinking:true,Water:>=0} bag && bag.Water==b.Bag!.Water-1,
            Kind.BuyBag=>a.Pouch is { } buy && delta==-buy.Price &&
                s.Camp?.Pouch is { } held && held.Item==buy.Item && held.Owned==buy.Owned+1,
            Kind.EquipBag=>a.Pouch is { } fit && s.Camp?.Pouch is { } worn && worn.Item==fit.Item &&
                worn.Owned==fit.Owned-1 && worn.Equipped==fit.Equipped+1 && worn.Storage==fit.Storage+fit.Capacity,
            _=>false
        };
    }
}

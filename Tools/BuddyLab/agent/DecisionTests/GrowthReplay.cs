using System.Text.Json;

// One archive is one evidence boundary. A dispatch row contains the state
// before execution. Later frames may repeat Last or show only part of a change.
internal static class GrowthReplay
{
    public static void Run(string[] paths)
    {
        if(paths.Length==0) throw new ArgumentException("Expected field archives");
        var report=new Report();
        int input=0;
        foreach(string path in paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var session=new Session(report,++input);
            int row=0;
            foreach(string line in File.ReadLines(path))
            {
                using var doc=JsonDocument.Parse(line);
                session.Observe(++row,doc.RootElement);
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(report.Summary(input)));
    }

    private enum Kind { ClassLesson, Profession, BuyRecipe, StudyRecipe, InspectBook,
        OpenKitchen, Cook, EatBuff, ConfirmHome, Hearth, StockWater }

    private sealed class Count
    {
        public int issued {get;set;}
        public int confirmed {get;set;}
        public int unconfirmed=>issued-confirmed;
        public int missingBaseline {get;set;}
        public int ambiguous {get;set;}
        public object? example {get;set;}
    }

    private sealed class Report
    {
        public readonly Dictionary<Kind,Count> counts=Enum.GetValues<Kind>().ToDictionary(k=>k,_=>new Count());
        public readonly Dictionary<string,int> legacy=[];
        public readonly Dictionary<int,int> trades=[];
        public readonly HashSet<int> knownBooks=[];
        public int frames,evenLevelLessons,notIssued,unmatched,portions,atTarget,bonusDishes,lastServing;
        public int bookConsumed,mealConsumed,knownOnInspection;
        public long waterCost,lessonCost;
        public object Summary(int files)=>new {
            files,frames,dispatch=new {legacyEffectsWithoutReceipt=legacy,notIssued,unmatched},
            episodes=counts,changes=new {evenLevelLessons,lessonCost,trades,bookConsumed,
                knownOnInspection,distinctKnownRecipes=knownBooks.Count,bonusDishes,
                mealConsumed,lastServing,portions,waterCost,atTarget}
        };

        public void Confirm(int input,int row,Attempt p,Snapshot s)
        {
            var count=counts[p.Kind];
            count.confirmed++;
            count.example??=new {input,issued=p.Row,consumed=p.Consumed,confirmed=row};
            switch(p.Kind)
            {
                case Kind.ClassLesson:
                case Kind.Profession:
                    var lesson=p.Command.Training!;
                    lessonCost+=lesson.Price;
                    if(lesson.Trade>0) trades[lesson.Trade]=trades.GetValueOrDefault(lesson.Trade)+1;
                    else if(p.Before.Level%2==0) evenLevelLessons++;
                    break;
                case Kind.InspectBook:
                    if(Book(s,p.Command)?.Known==true)
                    {
                        knownOnInspection++;
                        knownBooks.Add(p.Command.Book!.Spell);
                    }
                    break;
                case Kind.Cook:
                    if(Product(p.Before,p.Command)?.Bonus==true) bonusDishes++;
                    break;
                case Kind.StockWater:
                    portions+=p.Command.Pack!.Quantity;
                    waterCost+=p.Command.Pack.Price;
                    if(s.Bag?.Water==WaterPack.Target) atTarget++;
                    break;
            }
        }
    }

    private sealed record Attempt(int Row,Kind Kind,Snapshot Before,ActionPlan Command,double At)
    {
        public int? Consumed {get;set;}
        public double Timeout=>Kind switch {
            Kind.Hearth or Kind.EatBuff=>17, Kind.Cook=>8, Kind.StudyRecipe=>7, _=>3
        };
    }

    private sealed class Session(Report report,int input)
    {
        private Snapshot? previous;
        private (string Session,string Pid,string Host) episode;
        private long lastDispatch=-1;
        private Attempt? pending;

        public void Observe(int row,JsonElement root)
        {
            report.frames++;
            var frame=root.GetProperty("frame");
            var s=frame.Deserialize<Snapshot>() ??
                throw new InvalidDataException($"Missing snapshot in input {input}, row {row}");
            if(s.Camp is { } camp && !frame.GetProperty("Camp").TryGetProperty("Coins",out _))
                s=s with {Camp=camp with {Coins=-1}};
            string Key(string key)=>root.TryGetProperty(key,out var v)?v.ToString():"";
            var id=(Key("session"),Key("pid"),Key("hostStarted"));
            if(id!=episode || previous is not { } old || old.Dead || old.Seq>=s.Seq || old.Time>=s.Time)
            {
                pending=null;
                lastDispatch=-1;
            }
            episode=id;
            previous=s;
            if(s.Dead || s.Combat) { pending=null; return; }
            if(pending is { } p) Advance(row,s,p,frame);

            var effect=root.GetProperty("effect").GetString();
            if(effect is "claim" or "loot" or "gather" or "Sell" or "Drink" or "Eat" or "BuyBag" or "end")
                pending=null;
            var answer=root.GetProperty("answer").Deserialize<Answer>();
            var kind=Classify(answer?.Action);
            if(kind==null || effect!=answer!.Action.Op.ToString())
            {
                if(kind!=null) report.notIssued++;
                return;
            }
            var prior=pending;
            pending=null;
            if(!frame.TryGetProperty("Last",out _))
            {
                report.legacy[effect]=report.legacy.GetValueOrDefault(effect)+1;
                return;
            }
            if(s.Last is not {Issued:true} r || r.Seq!=answer.Seq || r.Seq>=s.Seq ||
                r.Seq<=lastDispatch || r.At<s.Time || r.Effect!=effect || r.Command!=answer.Action)
            {
                report.unmatched++;
                return;
            }
            lastDispatch=r.Seq;
            var count=report.counts[kind.Value];
            count.issued++;
            if(!Baseline(kind.Value,s,r.Command) || !Observed(frame,kind.Value,r.Command))
            {
                count.missingBaseline++;
                return;
            }
            if(prior?.Kind==kind) { count.ambiguous++; return; }
            pending=new(row,kind.Value,s,r.Command,r.At);
        }

        private void Advance(int row,Snapshot s,Attempt p,JsonElement frame)
        {
            if(s.Time-p.At>p.Timeout || (s.Map!=p.Before.Map && p.Kind!=Kind.Hearth))
            {
                pending=null;
                return;
            }
            if(s.Time<=p.At || !Observed(frame,p.Kind,p.Command)) return;
            if(p.Consumed==null && p.Kind==Kind.StudyRecipe && Book(s,p.Command) is {Owned:false})
            {
                p.Consumed=row;
                report.bookConsumed++;
            }
            if(p.Consumed==null && p.Kind==Kind.EatBuff && PortionSpent(p,s))
            {
                p.Consumed=row;
                report.mealConsumed++;
                if(p.Before.Camp!.Kitchen!.Count==1) report.lastServing++;
            }
            if(!Changed(p,s)) return;
            report.Confirm(input,row,p,s);
            pending=null;
        }
    }

    private static Kind? Classify(ActionPlan? a)=>a?.Op switch {
        Op.Learn when a.Training?.Trade>0=>Kind.Profession,
        Op.Learn=>Kind.ClassLesson,Op.BuyRecipe=>Kind.BuyRecipe,Op.StudyRecipe=>Kind.StudyRecipe,
        Op.InspectBook=>Kind.InspectBook,Op.OpenKitchen=>Kind.OpenKitchen,Op.Cook=>Kind.Cook,
        Op.EatBuff=>Kind.EatBuff,Op.ConfirmHome=>Kind.ConfirmHome,Op.Hearth=>Kind.Hearth,
        Op.StockWater=>Kind.StockWater,_=>null
    };

    private static Recipe? Book(Snapshot s,ActionPlan a)=>s.Camp?.Recipes?.FirstOrDefault(b=>
        b.Item==a.Item && b.Spell==a.Book?.Spell);

    private static Dish? Product(Snapshot s,ActionPlan a)=>s.Camp?.Kitchen?.Dishes?.FirstOrDefault(d=>d.Item==a.Item);

    private static bool PortionSpent(Attempt p,Snapshot s)
    {
        int before=p.Before.Camp!.Kitchen!.Count;
        return s.Camp?.Kitchen is { } k && k.Count==before-1 &&
            (k.Food==p.Command.Item || before==1 && k.Food==0);
    }

    // Missing fields deserialize to false or zero. Neither is evidence of
    // an absent aura, unlearned recipe, empty stack or completed cooldown.
    private static bool Observed(JsonElement frame,Kind kind,ActionPlan a)
    {
        static JsonElement Field(JsonElement el,string key)=>
            el.ValueKind==JsonValueKind.Object && el.TryGetProperty(key,out var v)?v:default;
        static bool Has(JsonElement el,string key)=>Field(el,key).ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
        static JsonElement Item(JsonElement list,int item)=>list.ValueKind==JsonValueKind.Array
            ?list.EnumerateArray().FirstOrDefault(x=>Field(x,"Item") is {ValueKind:JsonValueKind.Number} id && id.GetInt32()==item):default;

        var camp=Field(frame,"Camp");
        var kitchen=Field(camp,"Kitchen");
        switch(kind)
        {
            case Kind.BuyRecipe or Kind.StudyRecipe or Kind.InspectBook:
                var book=Item(Field(camp,"Recipes"),a.Item);
                return Has(book,"Owned") && Has(book,"Known") && (kind!=Kind.InspectBook || Has(book,"Checked"));
            case Kind.Cook:return Has(Item(Field(kitchen,"Dishes"),a.Item),"Owned");
            case Kind.OpenKitchen:return Has(kitchen,"Open");
            case Kind.EatBuff:return Has(kitchen,"Fed") && Has(kitchen,"Count") && Has(kitchen,"Food");
            case Kind.Hearth:return Has(Field(frame,"Bag"),"CanHearth") && Has(frame,"Pos");
            case Kind.ConfirmHome:return Has(Field(frame,"Bag"),"BindPrompt");
            default:return true;
        }
    }

    private static bool Baseline(Kind kind,Snapshot s,ActionPlan a)=>kind switch {
        Kind.ClassLesson or Kind.Profession=>a.Training is {Price:>=0,Trade:>=0} lesson &&
            s.Ui.Pane==Pane.Trainer && s.Camp is {Loaded:true} c && c.Coins>=lesson.Price &&
            c.Lessons?.Contains(lesson)==true && (lesson.Trade==0 || c.Skills?.Contains(lesson.Trade)==false),
        Kind.BuyRecipe=>s.Ui.Pane==Pane.Merchant && a.Book is {Owned:false,Known:false,Price:>0} offer &&
            Book(s,a)==offer && s.Camp?.Coins>=offer.Price,
        Kind.StudyRecipe=>a.Book is {Owned:true,Known:false} study && Book(s,a)==study,
        Kind.InspectBook=>a.Book is {Checked:false,Known:false} check && Book(s,a)==check,
        Kind.OpenKitchen=>s.Camp?.Kitchen is {Open:false},
        Kind.Cook=>a.Item>0 && s.Camp?.Kitchen is {Open:true,Owned:true} &&
            Product(s,a) is {Owned:>=0,Available:>0},
        Kind.EatBuff=>a.Item>0 && s.Camp?.Kitchen is {Fed:false,Count:>0} k && k.Food==a.Item,
        Kind.ConfirmHome=>s.Bag is {BindPrompt:true,Bind.Length:>1},
        Kind.Hearth=>s.Bag is {CanHearth:true,Bind.Length:>1,Area.Length:>0} b && b.Bind!=b.Area,
        Kind.StockWater=>s.Ui.Pane==Pane.Merchant && s.Bag?.Water>=0 &&
            a.Pack is {Quantity:>0,Price:>0} pack && pack.Item==a.Item && s.Camp?.Coins>=pack.Price &&
            s.Camp.Water?.Contains(pack)==true,
        _=>false
    };

    private static bool Changed(Attempt p,Snapshot s)
    {
        var b=p.Before;
        var a=p.Command;
        long? spent=b.Camp?.Coins>=0 && s.Camp?.Coins>=0?(long)b.Camp.Coins-s.Camp.Coins:null;
        return p.Kind switch {
            Kind.ClassLesson=>spent==a.Training!.Price && s.Ui.Pane==Pane.Trainer &&
                s.Camp is {Loaded:true} c && c.Lessons?.Any(x=>x.Token==a.Training.Token)==false,
            Kind.Profession=>spent==a.Training!.Price && s.Camp?.Skills?.Contains(a.Training.Trade)==true,
            Kind.BuyRecipe=>spent==a.Book!.Price && Book(s,a) is {Owned:true},
            Kind.StudyRecipe=>Book(s,a) is {Known:true,Owned:false},
            Kind.InspectBook=>Book(s,a) is {Checked:true} or {Known:true},
            Kind.OpenKitchen=>s.Camp?.Kitchen is {Open:true,Owned:true},
            Kind.Cook=>Product(s,a)?.Owned>Product(b,a)!.Owned,
            Kind.EatBuff=>p.Consumed!=null && s.Camp?.Kitchen?.Fed==true,
            Kind.ConfirmHome=>s.Bag is {BindPrompt:false,Bind.Length:>1} home &&
                home.Bind!=b.Bag!.Bind && home.Bind==home.Area,
            Kind.Hearth=>s.Bag is {CanHearth:false} dest && dest.Bind==b.Bag!.Bind && dest.Area==dest.Bind &&
                !s.Casting && (s.Map!=b.Map || s.Pos.Flat(b.Pos)>100),
            Kind.StockWater=>spent==a.Pack!.Price && s.Level==b.Level &&
                s.Bag?.Water==b.Bag!.Water+a.Pack.Quantity,
            _=>false
        };
    }
}

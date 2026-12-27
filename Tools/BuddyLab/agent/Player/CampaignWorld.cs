using System.Text.Json;

internal sealed partial class TrialWorld
{
    internal CampaignWorld? Journey {get;init;}
}

internal sealed class CampaignWorld
{
    private readonly string hero;
    private readonly TextWriter log;
    private readonly CampaignLoot loot;
    private readonly CampaignLedger ledger;
    private readonly HashSet<int> known;
    private readonly Shop[] shops;
    private static readonly Lazy<Dictionary<int,int>> money=new(WorldCompiler.CampaignRewards);
    private readonly int[] priorities;
    private readonly WaterPack pack;
    private ulong owner;
    private TrainerMenu? menu;
    private long menuVersion;
    public long Tick {get;set;}
    public int Collected {get;private set;}
    public int Sales {get;private set;}
    public int Lessons {get;private set;}
    public int Kills=>ledger.Kills;
    public CampaignPlan Plan {get;}
    public int ServiceReserve(int water)
    {
        int packs=(Math.Max(0,WaterPack.Target-water)+pack.Quantity-1)/pack.Quantity;
        return checked(Plan.Budget+packs*pack.Price);
    }
    public CampaignExperience Xp {get;}
    public TrialSpec Profile {get;private set;}

    public CampaignWorld(string hero,TextWriter log,TrialData data,CampaignAreas areas,CampaignLoot loot,int[] initial,Campaign.Settings config,CampaignStrategy? strategy=null)
    {
        this.hero=hero;
        this.log=log;
        this.loot=loot;
        Profile=data.Spec;
        Xp=new(Profile.Level);
        known=new(initial);
        ledger=new(hero,Xp);
        priorities=config.Priorities;
        pack=config.Water;
        shops=config.Vendors.Concat(config.Trainers).Select(id=>
        {
            var source=data.Map.Sources(id).Single(s=>!s.Optional && Pilot.Inside(1,s.Pos));
            return new Shop((ulong)id,id,source.Pos,false,config.Vendors.Contains(id),config.Trainers.Contains(id));
        }).ToArray();
        Plan=new(areas,shops,Profile.Zone,pack.Price){Strategy=strategy};
        Review();
    }

    private void Review(int coins=0)
    {
        Profile=CampaignStats.Profile(Profile,Xp.Level,known);
        var options=StudyCatalog.Offers(Xp.Level,known.ToArray(),[]);
        var eligible=priorities.Select(id=>options.FirstOrDefault(o=>o.Token==id)).OfType<Lesson>().ToArray();
        Plan.ReviewTraining(Plan.Strategy?.Training(eligible,coins)??eligible.FirstOrDefault());
    }

    private void Write(string kind,Point pos,int hp,int coins,long source=0,int entry=0,int level=0,int quest=0,int gain=0,string detail="")
    {
        var row=new CampaignEvent(hero,Tick,kind,Xp.Level,Xp.Total,hp,pos,Plan.Area,Plan.Zone,source,entry,level,quest,gain,coins,detail);
        log.WriteLine(JsonSerializer.Serialize(row));
    }

    public void Note(Snapshot s,string kind,int quest=0,string detail="",long id=0)=>
        Write(kind,s.Pos,s.Hp,s.Camp!.Coins,id,quest:quest,detail:detail);

    public void Kill(Actor mob,Point pos,int hp,int coins)
    {
        int gain=Xp.Kill(mob.Level);
        ledger.Credit(hero,Tick,(long)mob.Id,mob.Level,0,gain,Xp);
        Plan.Killed(mob,Tick*Campaign.Step);
        if(Plan.Active) Plan.Strategy?.Credit(Plan.Area);
        Write("kill",pos,(int)Math.Ceiling(100.0*hp/Profile.Hp),coins,(long)mob.Id,mob.Entry,mob.Level,gain:gain);
        if(Xp.Level!=Profile.Level) Review(coins);
    }

    public void Reward(int q,Point pos,int hp,ref int coins)
    {
        int gain=Xp.Reward(q);
        ledger.Credit(hero,Tick,0,0,q,gain,Xp);
        coins=checked(coins+money.Value[q]);
        Write("reward",pos,(int)Math.Ceiling(100.0*hp/Profile.Hp),coins,quest:q,gain:gain);
        if(Xp.Level!=Profile.Level) Review(coins);
    }

    public void Loot(Actor body,TrialInventory stock,Random random,ref int coins,ref int slots)
    {
        var drop=loot.Roll(body.Entry,random);
        coins=checked(coins+drop.Copper);
        stock.Store(drop,ref slots);
        Collected++;
    }

    public void Observe(Point pos,Dialog ui,TrialInventory stock,ref CampFrame town)
    {
        var nearby=Plan.Active?shops.Where(v=>v.Pos.Distance(pos)<60)
            .Select(v=>v with {Reach=v.Pos.Distance(pos)<=4.2f}).ToArray():[];
        town=town with {Shops=nearby,Junk=stock.Items.Select(i=>i.Stack).ToArray(),
            Menu=menu,KnownLessonTokens=menu==null?null:known.ToArray(),
            Lessons=ui.Pane==Pane.Trainer && Plan.Needed is { } next?[next with {Menu=menu}]:[],
            Water=ui.Pane==Pane.Merchant && town.Coins>=Plan.Budget+pack.Price?[pack]:[]};
    }

    public string? Dispatch(Snapshot s,ActionPlan a,TrialInventory stock,ref Dialog ui,ref int coins,ref int slots,ref int water)
    {
        if(a.Op is not (Op.VisitVendor or Op.VisitTrainer or Op.Learn or Op.Sell or Op.StockWater or Op.LeaveService)) return null;
        var shop=s.Camp!.Shops.FirstOrDefault(v=>v.Id==a.Id && v.Reach);
        if(shop==null || ui.Pane!=Pane.None && owner!=a.Id) throw new InvalidDataException("Service contact lost");
        switch(a.Op)
        {
            case Op.VisitVendor when shop.Vendor && ui.Pane==Pane.None:
                owner=a.Id;ui=new(Pane.Merchant);break;
            case Op.VisitTrainer when shop.Trainer && ui.Pane==Pane.None:
                owner=a.Id;menu=new(owner,shop.Entry,++menuVersion);ui=new(Pane.Trainer);break;
            case Op.Learn when ui.Pane==Pane.Trainer && a.Training is { } lesson &&
                lesson.Menu==menu && lesson with {Menu=null}==Plan.Needed &&
                TrainerMenu.MayLearn(s.Camp,a.Id,lesson,s.Level,simulation:true) &&
                coins>=lesson.Price && lesson.TeachingSpell is int learned && known.Add(learned):
                coins-=lesson.Price;
                Lessons++;
                Plan.Strategy?.Learned(learned);
                Review(coins);
                menu=new(owner,shop.Entry,++menuVersion);
                break;
            case Op.Sell when ui.Pane==Pane.Merchant && a.Sale is { } sale && stock.Sell(sale,ref slots,ref coins):
                Sales++;
                break;
            case Op.StockWater when ui.Pane==Pane.Merchant && a.Pack==pack && pack.Fits(s) && s.Camp.Water!.Contains(pack):
                coins-=pack.Price;
                if(water==0) slots--;
                water+=pack.Quantity;
                break;
            case Op.LeaveService when ui.Pane is Pane.Trainer or Pane.Merchant:
                ui=new();owner=0;menu=null;break;
            default:throw new InvalidDataException("Unconfirmed service");
        }
        Write(a.Op.ToString(),s.Pos,s.Hp,coins,(long)a.Id,a.Training?.Token??a.Item);
        return a.Op.ToString();
    }

    public void End()=>ledger.End();
}

internal static partial class WorldCompiler
{
    internal static Dictionary<int,int> CampaignRewards()=>Rows("quest_template")
        .ToDictionary(row=>row.Int("ID"),row=>row.Int("RewardMoney"));
}

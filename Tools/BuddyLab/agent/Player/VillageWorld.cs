// Simulated services are bound to the observed contact and menu. Only this
// adapter mutates the character. Prices and ranks come from the local catalog.
internal sealed class VillageWorld
{
    private readonly VillageProfile village;
    private readonly Shop[] shops;
    private readonly Point[] fires;
    private readonly int level;
    private int[] skills=[];
    private Lesson[] lessons=[];
    private long revision;
    private TrainerMenu? menu;
    private int reviewed;
    private Recipe book;
    private readonly Dish[] dishes;
    private int rank;
    private bool kitchen,fed,prompt,ready=true;
    private string bind="";
    private ulong owner;
    private double auraAt,arrival;
    public HomeInn Inn {get;}
    public int[] Spells {get;private set;}
    public bool Casting=>arrival>0;

    public VillageWorld(TrialData data)
    {
        village=data.Spec.Village!;
        level=data.Spec.Level;
        Spells=StudyCatalog.ClassThrough(level-1);
        var stops=village.Residents.Zip(data.Stops).ToDictionary(p=>p.First,p=>p.Second);
        Inn=new(village.Name,village.Map,stops[village.Inn]);
        book=village.Pattern with {Position=stops[village.Pattern.Vendor]};
        dishes=[..village.Dishes];
        fires=stops.Where(p=>p.Key<0).Select(p=>p.Value).ToArray();
        shops=stops.Where(p=>p.Key>0).Select(p=>new Shop((ulong)p.Key,p.Key,p.Value,false,
            p.Key==village.Inn || p.Key==book.Vendor,village.Teachers.ContainsKey(p.Key),p.Key==village.Inn,
            village.Teachers.GetValueOrDefault(p.Key))).ToArray();
    }

    public void Advance(double now,ref Point pos)
    {
        if(Casting && now>=arrival)
        {
            pos=Inn.Pos;
            ready=false;
            arrival=0;
        }
        if(auraAt>0 && now>=auraAt)
        {
            fed=true;
            auraAt=0;
        }
    }

    public void Observe(Point pos,Dialog ui,ref Supplies bag,ref CampFrame town)
    {
        var near=shops.Where(x=>x.Pos.Distance(pos)<55).Select(x=>x with {Reach=x.Pos.Distance(pos)<=4.2}).ToArray();
        var bonus=dishes.First(d=>d.Bonus);
        var visible=dishes.Where(d=>d.Item!=village.TaughtDish || book.Known).ToArray();
        var stove=new KitchenState(kitchen,kitchen,fed,rank,bonus.Item,bonus.Owned,fires,visible);
        bag=bag with {CanHearth=ready,Bind=bind,Area=pos.Distance(Inn.Pos)<=5?Inn.Name:"",BindPrompt=prompt};
        Recipe[] recipes=skills.Contains(book.Skill)?[book]:[];
        var professions=ProfessionFrame.Observe(skills.Select(x=>(x,x==book.Skill?(int?)rank:null,(int?)null))
            .ToArray(),Spells,recipes) with {Primary=village.Primary,DruidTrial=true};
        town=town with {Shops=near,Skills=skills,ClassReviewed=reviewed,Lessons=lessons,
            Menu=menu,Professions=professions,KnownLessonTokens=Spells,
            Water=ui.Pane==Pane.Merchant && owner==(ulong)village.Inn?village.Packs:[],
            Recipes=recipes,Kitchen=stove,
            Ingredients=dishes.Where(d=>d.Available>0).SelectMany(d=>d.Materials).Distinct().ToArray()};
    }

    private void Menu(int trade)
    {
        menu=new(owner,shops.Single(n=>n.Id==owner).Entry,++revision);
        lessons=StudyCatalog.Offers(level,Spells,skills).Where(l=>l.Trade==trade)
            .Select(l=>l with {Menu=menu}).ToArray();
        if(trade==0 && lessons.Length==0) reviewed=level;
    }

    private bool CloseEnough(Snapshot s,ulong id)=>s.Camp!.Shops.Any(x=>x.Id==id && x.Reach);

    public string? Dispatch(Snapshot s,ActionPlan a,ref Dialog ui,ref int coins,ref int water,ref int slots)
    {
        var shop=s.Camp!.Shops.FirstOrDefault(x=>x.Id==a.Id && x.Reach);
        bool contact=owner!=0 && a.Id==owner && CloseEnough(s,owner);
        bool vendor=contact && ui.Pane==Pane.Merchant;
        bool free=ui.Pane==Pane.None && !Casting;
        switch(a.Op)
        {
            case Op.VisitInn when free && shop is {Inn:true}:
                owner=a.Id;ui=new(Pane.Gossip);break;
            case Op.ChooseService when contact && shop is {Inn:true} && ui.Pane==Pane.Gossip:
                prompt=true;break;
            case Op.ConfirmHome when contact && prompt && shop is {Inn:true}:
                bind=Inn.Name;prompt=false;ui=new();owner=0;break;
            case Op.VisitTrainer when free && shop is {Trainer:true}:
                owner=a.Id;ui=new(Pane.Trainer);Menu(shop.Trade);break;
            case Op.Learn when contact && ui.Pane==Pane.Trainer && a.Training is { } lesson &&
                lesson.Menu==menu && lessons.Contains(lesson) && lesson.Price<=coins &&
                TrainerMenu.MayLearn(s.Camp,owner,lesson,level,simulation:true) && lesson.TeachingSpell is {} taught:
                if(lesson.Trade==0) Spells=[..Spells,taught];
                else
                {
                    if(StudyCatalog.Primary(lesson.Trade) &&
                        !ProfessionFrame.Selected(skills,village.Primary).Contains(lesson.Trade)) return "trade-limit";
                    skills=[..skills,lesson.Trade];
                    if(lesson.Trade==book.Skill) rank=1;
                }
                coins-=lesson.Price;
                Menu(lesson.Trade);break;
            case Op.VisitVendor when free && shop is {Vendor:true}:
                owner=a.Id;ui=new(Pane.Merchant);break;
            case Op.StockWater when vendor && a.Pack is { } pack && s.Camp.Water!.Contains(pack) && pack.Fits(s):
                coins-=pack.Price;water+=pack.Quantity;break;
            case Op.InspectBook when free && a.Item==book.Item && skills.Contains(book.Skill):
                book=book with {Checked=true};break;
            case Op.BuyRecipe when vendor && shop?.Entry==book.Vendor && a.Book==book &&
                book.Checked && !book.Known && !book.Owned && rank>=book.Required && slots>0 && coins>=book.Price:
                book=book with {Owned=true};coins-=book.Price;slots--;break;
            case Op.StudyRecipe when free && book.Owned && !book.Known && a.Book==book && rank>=book.Required:
                book=book with {Owned=false,Known=true};slots++;break;
            case Op.LeaveService when contact && ui.Pane is Pane.Trainer or Pane.Merchant:
                owner=0;menu=null;lessons=[];ui=new();break;
            case Op.OpenKitchen when free && !kitchen && skills.Contains(185):
                kitchen=true;break;
            case Op.Cook when free && kitchen && fires.Any(f=>f.Distance(s.Pos)<=8):
                int index=Array.FindIndex(dishes,d=>d.Item==a.Item);
                if(index<0 || dishes[index] is not {Available:>0} meal || meal.Owned==0 && slots<=0 ||
                    meal.Item==village.TaughtDish && !book.Known) return "recipe-unavailable";
                if(meal.Owned==0) slots--;
                dishes[index]=meal with {Owned=meal.Owned+1,Available=meal.Available-1};
                if(meal.Trains) rank++;
                break;
            case Op.CloseKitchen when kitchen:kitchen=false;break;
            case Op.EatBuff when free && !kitchen && auraAt==0 && !fed:
                int i=Array.FindIndex(dishes,d=>d.Item==a.Item && d.Bonus && d.Owned>1);
                if(i<0) return "food-reserve";
                dishes[i]=dishes[i] with {Owned=dishes[i].Owned-1};
                auraAt=s.Time+10;break;
            case Op.Hearth when free && ready && bind==Inn.Name && a.Point==Inn.Pos && a.Item==6948:
                arrival=s.Time+10;break;
            default:return null;
        }
        return a.Op.ToString();
    }
}

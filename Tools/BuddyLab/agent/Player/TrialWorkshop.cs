// Controlled world data. The Director only receives the observations below,
// never the rolls, the future dialog or the list of scheduled changes.
internal sealed record TrialLesson(Shop Tutor,int Skill,int Value,int Cap,int Prerequisite,int Learned,
    int Level,int Required,int Price,int NewCap);
internal sealed record TrialDish(int Skill,int Value,int Cap,int Recipe,int Item,int Yield,Material[] Inputs,
    Shop Seller,WaterPack Pack,int Fire,Point At);
internal sealed class TrialWorkshop(TrialLesson lesson,TradeNode node,TrialDish dish,int[] primary,int[] classBook,
    Dictionary<int,int> initial,int drink,double roll,TrialDish? second=null)
{
    private readonly Dictionary<int,int> goods=new(initial),held=[];
    private readonly HashSet<int> learned=[..classBook,lesson.Prerequisite,dish.Recipe,
        ..(second==null?Array.Empty<int>():new[]{second.Recipe})];
    private int rank=lesson.Value,cap=lesson.Cap,cooking=dish.Value;
    private long menu;
    private bool kitchen,fed,harvested;
    private (ActionPlan command,double at)? scheduled;
    internal bool LostTeacher {get;set;}
    internal bool HiddenNode {get;init;}
    internal bool MissingShop {get;init;}
    internal bool ChangeMenu {get;set;}
    internal bool WithholdOrder {get;init;}
    internal bool DebitWhenEating {get;init;}
    internal bool AdvanceSecondCook {get;init;}
    internal bool TeacherOpen {get;private set;}
    internal int Gathered {get;init;}=1;
    internal double SkillDelay {get;init;}
    private double? rankAt;
    internal int Harvests {get;private set;}
    internal int Bought {get;private set;}
    internal int Lessons {get;private set;}
    internal int Portions {get;private set;}
    internal int Eaten {get;private set;}
    internal int ProtectedLosses {get;private set;}
    internal double PaymentDelay {get;init;}=.8;
    internal double? DeliveryDelay {get;init;}
    internal double MealDuration {get;init;}=10;
    internal int Stock(int item)=>goods.GetValueOrDefault(item);
    internal void Receive(int item)=>goods[item]=Stock(item)+1;
    internal void Reserve(int item,int quantity)=>held[item]=held.GetValueOrDefault(item)+quantity;
    internal void Pay(QuestPart part)
    {
        if(part.Item==0) return;
        if(Stock(part.Item)<part.Need) throw new InvalidDataException("Trial turn-in missing material");
        goods[part.Item]-=part.Need;
        held[part.Item]=Math.Max(0,held.GetValueOrDefault(part.Item)-part.Need);
    }
    private Shop Teacher=>lesson.Tutor;
    private Lesson Offer(TrainerMenu observed)=>new(ChangeMenu?1:2,ChangeMenu?71113:71203,
        "Trade rank",lesson.Price+(ChangeMenu?1:0),lesson.Skill)
        {Menu=observed,Rank=new(lesson.Required,lesson.NewCap,lesson.Level,lesson.Learned)};
    private bool Offered=>rank>=lesson.Required && !learned.Contains(lesson.Learned);
    private bool Eating=>scheduled?.command.Op==Op.EatBuff;
    private TrialDish[] Rows=>second==null?[dish]:[second,dish];
    private TrialDish? Selected(ActionPlan a)=>Rows.SingleOrDefault(row=>row.Item==a.Item &&
        row.Recipe==a.Trade?.Spell && row.Skill==a.Trade?.Skill);
    internal void Observe(Point pos,Dialog ui,int coins,int water,ref Supplies bag,ref CampFrame town)
    {
        Shop Seen(Shop n)=>n with {Reach=n.Pos.Distance(pos)<=4.2};
        List<Shop> shops=[];
        if(!LostTeacher) shops.Add(Seen(Teacher));
        if(!MissingShop) shops.Add(Seen(dish.Seller));
        TrainerMenu? observed=ui.Pane==Pane.Trainer && !LostTeacher?
            new(Teacher.Id,Teacher.Entry,menu+(ChangeMenu?1:0)):null;
        bool merchant=ui.Pane==Pane.Merchant && !MissingShop;
        Dish Row(TrialDish source,int i)=>new(i,source.Item,kitchen?
            source.Inputs.Min(m=>Stock(m.Item)/m.Required):0,Stock(source.Item),true,false,
            source.Inputs.Select(x=>x.Item).ToArray(),source.Inputs.Select(x=>x with {Owned=Stock(x.Item)}).ToArray());
        var menuDishes=Rows.Select((recipe,index)=>Row(recipe,index+1)).ToArray();
        var best=menuDishes.Where(m=>m.Bonus && m.Owned>0).OrderByDescending(m=>m.Owned).ThenBy(m=>m.Item).FirstOrDefault();
        var room=new KitchenState(kitchen,kitchen,fed,cooking,best?.Item??0,best?.Owned??0,[dish.At],menuDishes);
        var known=new ProfessionFrame([new(lesson.Skill,true,rank,cap,[],[]),
            new(dish.Skill,true,cooking,dish.Cap,second==null?[dish.Recipe]:[second.Recipe,dish.Recipe],[])],
            learned.Order().ToArray(),[],[],[dish.Fire],primary)
            {Nodes=harvested || HiddenNode?[]:[node],Committed=new(held),DruidTrial=true};
        bag=bag with {Drink=drink,Water=water,Eating=Eating};
        town=town with {Shops=[..shops],Coins=coins,Skills=[lesson.Skill,dish.Skill],Kitchen=room,
            Ingredients=menuDishes.SelectMany(m=>m.Materials).Where(x=>!FieldKitchenSafety.Staple(x)).Distinct().ToArray(),
            Reagents=merchant?[dish.Pack]:[],Water=merchant && WaterPack.Standard(dish.Pack.Item)?[dish.Pack]:[],
            Menu=observed,Lessons=observed!=null && Offered?[Offer(observed)]:[],Stock=new(goods),Professions=known};
    }

    internal string Dispatch(Snapshot s,ActionPlan order,ref Dialog ui,ref int coins)
    {
        if(scheduled!=null && order.Op!=Op.LeaveService || !FieldSafety.Allowed(s,order,true)) return "trade-invalid";
        double delay=0;
        switch(order.Op)
        {
            case Op.VisitTrainer when !LostTeacher && order.Id==Teacher.Id:
                menu+=2;TeacherOpen=true;ui=new(Pane.Trainer);break;
            case Op.VisitVendor when !MissingShop && order.Id==dish.Seller.Id:
                ui=new(Pane.Merchant);break;
            case Op.LeaveService:ui=new();TeacherOpen=false;break;
            case Op.OpenKitchen:kitchen=true;break;
            case Op.CloseKitchen:kitchen=false;break;
            case Op.HarvestTrade when !harvested && order.Id==node.Id && !HiddenNode:
                delay=1.5;break;
            case Op.Learn when s.Camp?.Menu is {} current && Offered &&
                !LostTeacher && order.Training==Offer(current):
                coins-=order.Training.Price;delay=PaymentDelay;break;
            case Op.StockReagent when order.Pack==dish.Pack && !MissingShop:
                coins-=dish.Pack.Price;delay=DeliveryDelay??PaymentDelay;break;
            case Op.Cook when kitchen && Selected(order) is {} recipe &&
                recipe.Inputs.All(m=>Stock(m.Item)>=m.Required):delay=2;break;
            case Op.EatBuff when Selected(order)!=null && !fed && Stock(order.Item)>1:
                if(DebitWhenEating) {goods[order.Item]--;Eaten++;}
                delay=MealDuration;break;
            default:return "trade-missing";
        }
        if(delay>0 && !(WithholdOrder && order.Op is Op.StockReagent or Op.Learn))
            scheduled=(order,s.Time+delay);
        return order.Op==Op.HarvestTrade?"harvest":order.Op.ToString();
    }

    internal void Interrupt(ref Dialog ui)
    {
        if(scheduled?.command.Op is Op.Cook or Op.HarvestTrade or Op.EatBuff) scheduled=null;
        kitchen=false;
        if(ui.Pane is Pane.Trainer or Pane.Merchant) ui=new();
    }
    internal void Advance(double time,ref Dialog ui,ref int water,ref int slots)
    {
        if(rankAt<=time) {rank++;rankAt=null;}
        if(LostTeacher && ui.Pane==Pane.Trainer) ui=new();
        if(scheduled is not {} next || time+1e-8<next.at) return;
        scheduled=null;
        switch(next.command.Op)
        {
            case Op.HarvestTrade:
                harvested=true;
                if(Stock(node.Item)==0) slots--;
                if(Gathered<1 || Gathered>node.Capacity) throw new InvalidDataException("invalid harvest");
                goods[node.Item]=Stock(node.Item)+Gathered;
                Harvests++;
                if(TradeGain.Gather(rank,node.Required).Predict(rank,cap,roll))
                {
                    if(SkillDelay>0) rankAt=time+SkillDelay;
                    else rank++;
                }
                break;
            case Op.Learn:
                learned.Add(lesson.Learned);cap=lesson.NewCap;Lessons++;break;
            case Op.StockReagent:
                var pack=dish.Pack;
                if(Stock(pack.Item)==0) slots--;
                goods[pack.Item]=Stock(pack.Item)+pack.Quantity;
                if(WaterPack.Standard(pack.Item)) water+=pack.Quantity;
                Bought++;
                break;
            case Op.Cook:
                var selected=Selected(next.command)??throw new InvalidDataException("unobserved dish");
                foreach(var m in selected.Inputs)
                {
                    goods[m.Item]-=m.Required;
                    if(WaterPack.Standard(m.Item)) water-=m.Required;
                    if(Stock(m.Item)==0) slots++;
                    if(Stock(m.Item)<held.GetValueOrDefault(m.Item)) ProtectedLosses++;
                }
                if(Stock(selected.Item)==0) slots--;
                goods[selected.Item]=Stock(selected.Item)+selected.Yield;
                Portions+=selected.Yield;
                if(AdvanceSecondCook && Portions==2 && cooking<selected.Cap) cooking++;
                break;
            case Op.EatBuff:
                if(!DebitWhenEating) {goods[next.command.Item]--;Eaten++;}
                fed=true;break;
        }
    }
}

internal sealed partial class TrialWorld
{
    internal void Declined(Receipt rejected)
    {
        if(rejected.Issued || Workshop==null) throw new InvalidOperationException();
        receipt=rejected;
    }

    // Exogenous events between planning and execution in the closed trial.
    internal void TrialSpace(int free)
    {
        if(Workshop==null || free<0 || free>Spec.BagSlots) throw new InvalidDataException("trial slots");
        slots=free;
    }
    internal void CrossNode(Point at,Point to)
    {
        if(Workshop==null || enemies.Count!=0 || at.Distance(pos)>10) throw new InvalidDataException("trial patrol");
        int health=Spec.Hit*2;
        enemies.Add(new(new(5,99001,at,Spec.Level,Hostile:true,Health:health),health,5,2){NextHit=now+.9});
        Patrol(5,to);
    }
    internal TrialWorkshop? Workshop {get;private set;}
    internal void StockWorkshop(TrialWorkshop workshop,int copper)
    {
        if(now!=0 || Workshop!=null || accepted.Count==0 || copper<0 || Journey!=null || Village!=null)
            throw new InvalidDataException("Invalid trial stock");
        Workshop=workshop;
        coins=copper;
        for(int i=0;i<data.Goals.Length;i++)
        {
            var g=data.Goals[i];
            if(!Open(g.Quest) || g.Item<=0 || workshop.Stock(g.Item)<g.Need) continue;
            counts[i]=g.Need;
            workshop.Reserve(g.Item,g.Need);
        }
    }
}

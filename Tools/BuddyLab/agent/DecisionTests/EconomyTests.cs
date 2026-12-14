internal static class EconomyTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidOperationException(why);
    }

    private static Snapshot Frame(int n)=>new(n,n*.1,default,Stage.Unknown,Stage.Unknown,[],new(),
        Bag:new(false,"",159,false,null,0,Water:20),Camp:new([],[],100,[],true),
        Work:[],Journal:[],Completed:[],Resources:[]);

    private static void Containers()
    {
        var cache=new Resource(17,3719,new(-3,0,0),true,true);
        var s=Frame(1) with {Resources=[cache]};
        bool Allowed(Snapshot state,params ulong[] free)=>EconomyRules.Filter(state,free).Resources!.Any(r=>r.Cache);
        Check(Allowed(s,17),"free barrel behind hero");
        Check(!Allowed(s),"occupied cache");
        Check(!Allowed(s with {Slots=0},17),"full inventory");
        Check(!Allowed(s with {Resources=[cache with {Entry=int.MaxValue}]},17),"unknown cache");
        Check(!Allowed(s with {Resources=[cache with {Cache=false}]},17),"locked or non-generic");
        Check(!Allowed(s with {Work=[new(12,80,0,3,[],[cache.Entry],[])]},17),"quest container");
        var patrol=new Actor(2,88,new(40,0,0),Hostile:true);
        Check(!Allowed(s with {Units=[patrol],ForecastPositions=new Dictionary<ulong,Point>{{2,default}}},17),
            "patrol at destination");
        Check(!Allowed(s with {Combat=true},17),"combat");
        var open=s with {Ui=new(Pane.Loot,LootId:17)};
        var take=new ActionPlan(Op.TakeLoot,"loot",Id:17);
        Check(EconomyRules.CanTake(open,take),"known source");
        Check(!EconomyRules.CanTake(open with {Units=[patrol with {Pos=default}]},take),"threat after open");
        var body=patrol with {Id=17,Dead=true,Reach=true,Pos=default,OwnLoot=true};
        var own=open with {Resources=[],Units=[body]};
        Check(EconomyRules.CanTake(own,take),"own drop");
        var recovering=own with {Ui=new(),Mana=76,Hp=94};
        var target=new IntentChoice(IntentKind.Loot,17);
        var rest=new IntentChoice(IntentKind.Recover);
        IntentChoice? Pick(Snapshot input)=>IntentChoices.Select(input,rest,_=>true,preferLoot:true);
        Check(Pick(recovering with {Mana=74})!=target,"respect the initial recovery threshold");
        Check(IntentChoices.Select(recovering,rest,_=>true)?.Kind==IntentKind.Recover,"control defers loot");
        Check(Pick(recovering)==target,"recoverable mana deficit cannot hide nearby own loot");
        Check(Pick(recovering with {Hp=60})!=target,"health before loot");
        Check(Pick(recovering with {Slots=0})!=target,"no free slot");
        Check(Pick(recovering with {Units=[body with {Reach=false}]})!=target,"no detour before rest");
        Check(Pick(recovering with {Units=[body,patrol with {Pos=default}]})!=target,"unsafe approach");
        Check(Pick(recovering with {Bag=recovering.Bag! with {Drinking=true}})!=target,"do not interrupt drinking");
        Check(Pick(recovering with {Ui=new(Pane.Merchant)})!=target,"do not interrupt trade");
        Check(!EconomyRules.CanTake(own with {Units=[body with {OwnLoot=false}]},take),"ownership lost");
        Check(!EconomyRules.CanTake(own with {Ui=new(Pane.Loot,LootId:19)},take),"wrong window");
    }

    private static void Effects()
    {
        var before=Frame(1) with {Ui=new(Pane.Loot,LootId:17),Units=[new(17,88,default,Dead:true,OwnLoot:true,Reach:true)]};
        var action=new ActionPlan(Op.TakeLoot,"loot",Id:17);
        var next=Frame(2) with {Last=new(1,action,"loot",.1)};
        bool Confirm(Snapshot after)=>EconomyProof.Loot(before,after,action);
        Check(!Confirm(next),"disappearance or receipt alone");
        var money=next with {Camp=next.Camp! with {Coins=101}};
        Check(Confirm(money),"coins only");
        Check(Confirm(next with {Slots=9}),"new occupied slot");
        Check(Confirm(next with {Bag=next.Bag! with {Water=21}}),"stack changed");
        Check(!Confirm(money with {Last=new(0,action,"loot",.1)}),"old receipt");
        Check(!Confirm(money with {Last=new(1,action,"held",.1)}),"refused");
        Check(!Confirm(money with {Map=0}),"different map");
        Check(!Confirm(money with {Units=before.Units}),"source still pending");
        Check(!Confirm(money with {Seq=1}),"duplicate snapshot");
        Check(!Confirm(money with {Time=6}),"stale effect");
        Check(!Confirm(next with {Slots=-1}),"invalid slot count");
        Check(!Confirm(next with {Slots=9,Camp=next.Camp! with {Coins=99}}),"conflicting debit");
    }

    private static void Trades()
    {
        var stack=new Junk(4,700,0,1,2,35);
        var s=Frame(1);
        var town=s.Camp! with {Junk=[stack]};
        var before=s with {Camp=town};
        var action=new ActionPlan(Op.Sell,"sell",Item:700,Sale:stack);
        var after=Frame(2) with {Camp=town with {Junk=[],Coins=170},Slots=11};
        Check(EconomyProof.Trade(before,after,action,[]),"sold a stack");
        Check(!EconomyProof.Trade(before,after,action,[new(stack)]),"sale list alone is not inventory");
        Check(!EconomyProof.Trade(before,after with {Camp=town},action,[]),"sale without money");
        var offer=new BagState(123,8,90,20,0,0,16,1,90);
        before=before with {Camp=town with {Pouch=offer}};
        action=new(Op.BuyBag,"buy",Item:123,Pouch:offer);
        after=after with {Slots=9,Camp=town with {Coins=10,Pouch=offer with {Owned=1}}};
        Check(EconomyProof.Trade(before,after,action,[]),"bought bag");
        Check(!EconomyProof.Trade(before,after with {Camp=town with {Coins=10,Pouch=offer}},action,[]),
            "debit without bag");
        before=after;
        action=new(Op.EquipBag,"fit",Item:123,Pouch:before.Camp!.Pouch);
        after=after with {Slots=18,Camp=before.Camp with {Pouch=offer with {Equipped=1,Storage=24}}};
        Check(EconomyProof.Trade(before,after,action,[]),"eight added slots");
        Check(!EconomyProof.Trade(before,after with {Slots=10},action,[]),"missing inventory capacity");
    }

    public static void Run()
    {
        Containers();
        Effects();
        Trades();
        Console.WriteLine("D3 economy checks passed");
    }
}

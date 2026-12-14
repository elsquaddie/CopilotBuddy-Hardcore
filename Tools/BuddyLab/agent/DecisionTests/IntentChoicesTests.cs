internal static class IntentChoicesTests
{
    public static void Run()
    {
        var box=new Resource(11,100,new(4,0,0),true,true);
        var next=box with {Id=12,Pos=new(2,0,0)};
        var foe=new Actor(31,200,new(3,0,0),Attacker:true,Hostile:true,Free:false);
        var body=foe with {Dead=true,OwnLoot=true,Reach=true};
        var s=new Snapshot(1,1,default,Stage.Active,Stage.Absent,[],new(),Resources:[box]);
        var cache=new IntentChoice(IntentKind.Cache,box.Id);
        var defend=new IntentChoice(IntentKind.Defend,foe.Id);
        var recover=new IntentChoice(IntentKind.Recover);
        var loot=new IntentChoice(IntentKind.Loot,body.Id);
        var wait=new IntentChoice(IntentKind.Wait);

        Expect("cache",s,cache);
        Expect("closer cache cannot steal focus",s with {Resources=[next,box]},cache,cache);
        Expect("switch after denial",s with {Resources=[box,next]},new(IntentKind.Cache,next.Id),cache,cache);
        Expect("occupied cache disappeared",s with {Resources=[]},null,cache);
        Expect("quest object",s with {Resources=[box with {Cache=false}]},null,cache);
        Expect("last slot reserved",s with {Slots=1},null);
        Expect("guard",s with {Guarding=true},null);
        Expect("out of range",s with {Resources=[box with {Pos=new(46,0,0)}]},null);

        var fight=s with {Combat=true,Hp=35,Units=[foe],Casting=true};
        Expect("attack preempts even during cast",fight,defend,cache);
        Expect("unseen attacker",fight with {Units=[body]},wait,defend);
        Expect("combat flag lag",s with {Units=[foe]},defend);
        var rival=foe with {Id=32};
        Expect("keep equal attacker",fight with {Units=[rival,foe],Target=rival.Id},defend,defend);
        Expect("active attacker before stunned",fight with {Units=[foe with {Stunned=true},rival]},
            new(IntentKind.Defend,rival.Id),defend);
        var after=s with {Units=[body]};
        Expect("heal before loot",after with {Hp=52},recover,defend);
        Expect("rest before travelling",after with {Mana=60},recover);
        Expect("finish recovery",after with {Hp=91},recover,recover);
        Expect("own corpse even though Free is false",after,loot,recover);
        Expect("last slot usable for loot",after with {Slots=1},loot);
        Expect("full bags",after with {Slots=0},null,loot);
        Expect("released corpse",after with {Units=[body with {OwnLoot=false}],Resources=[]},null,loot);
        Expect("living occupied actor",s with {Units=[foe with {Attacker=false,OwnLoot=true}],Resources=[]},null);
        Expect("stable loot",after with {Units=[body with {Id=33,Pos=default},body]},loot,loot);
        Expect("denied loot",after,cache,loot,loot);
        Expect("foreign window",after with {Ui=new(Pane.Loot,LootId:99)},wait,loot);
        Expect("cast in progress",s with {Casting=true},wait);

        var patrol=foe with {Attacker=false,Pos=new(60,0,0)};
        Expect("unsafe path",after with {Units=[body,patrol with {Pos=new(2,0,0)}]},null);
        Expect("predicted danger",s with {Units=[patrol],
            ForecastPositions=new Dictionary<ulong,Point>{{patrol.Id,box.Pos}}},null);
    }

    private static void Expect(string scenario,Snapshot s,IntentChoice? expected,IntentChoice? current=null,
        IntentChoice? denied=null)
    {
        var actual=IntentChoices.Select(s,current,c=>c!=denied);
        if(actual!=expected) throw new InvalidOperationException($"{scenario}: expected {expected}, got {actual}");
    }
}

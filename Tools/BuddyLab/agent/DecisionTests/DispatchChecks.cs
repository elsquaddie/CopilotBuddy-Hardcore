internal static partial class AutoTargets
{
    // Count calls on the adapter boundary. A choice, a receipt and a world effect are distinct.
    internal static int Calls(Snapshot sent,Snapshot live,ActionPlan action)
    {
        using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
        int count=0;
        var receipt=lane.Run(sent,live,new(sent.Seq,action,0),100,false,
            a=>{ count++; return a.Op switch {
                Op.Interact=>"interact",Op.TakeLoot=>"loot",Op.Heal=>"heal",Op.Potion=>"Potion",Op.Focus=>"focus",
                Op.Melee=>"melee",Op.Cast=>"cast",Op.Kite or Op.Escape or Op.Walk=>"walk",
                _=>throw new InvalidOperationException(a.Op.ToString()) }; },
            ()=>live.Time);
        Check(receipt.Issued==(count==1),"receipt and spy disagree");
        return count;
    }
    private static void ChangedOpening(Snapshot s,ActionPlan action,List<string> errors)
    {
        var u=s.Units.Single();
        var f=s with {Seq=s.Seq+1,Time=s.Time+.1};
        var v=f.Vitals!;
        Snapshot Change(int id,Func<Ability,Ability> update)=>f with
            {Vitals=v with {Skills=v.Skills.Select(k=>k.Base==id?update(k):k).ToArray()}};
        var cases=new Dictionary<string,Snapshot>
        {
            ["hp31"]=f with {Hp=31},["map"]=f with {Map=f.Map+1},
            ["guid"]=f with {Units=[u with {Id=u.Id+100}]},
            ["entry"]=f with {Units=[u with {Entry=u.Entry+1}]},
            ["level"]=f with {Units=[u with {Level=u.Level-1}]},
            ["rank"]=Change(5176,k=>k with {Rank=k.Rank+1}),
            ["form"]=f with {Form=(s.Form??0)+1},["mana"]=f with {Vitals=v with {Mana=0}},
            ["stun"]=f with {Vitals=v with {Stunned=true}},
            ["sight"]=f with {Units=[u with {Sight=false}]},
            ["owner"]=f with {Units=[u with {Free=false}]},
            ["link"]=f with {LinkRecovering=true},
            ["cost"]=Change(5176,k=>k with {Cost=k.Cost+1}),
            ["castTime"]=Change(5176,k=>k with {CastMs=k.CastMs+50}),
            ["range"]=Change(5176,k=>k with {Range=k.Range-1}),
            ["healCost"]=Change(5185,k=>k with {Cost=k.Cost+1}),
            ["noHeal"]=f with {Vitals=v with {Skills=v.Skills.Where(k=>k.Base!=5185).ToArray()}},
            ["late"]=f with {Units=[u with {Attacker=true}]},
            ["noWork"]=f with {Work=null},["noJournal"]=f with {Journal=null}
        };
        int denied=0,controls=0;
        foreach(var (label,changed) in cases)
        {
            int calls=Calls(s,changed,action),unchanged=Calls(s,f,action);
            controls+=unchanged;
            denied+=calls;
            if(calls!=0 || unchanged!=1) errors.Add(label+"="+calls+"/"+unchanged);
        }
        Console.WriteLine($"M01-01/04/05 hp=87 unchanged={controls}/{cases.Count} unsafe={denied}/{cases.Count} hp31={Calls(s,cases["hp31"],action)}");
        var body=u with {Pos=f.Pos,Dead=true,OwnLoot=true,Reach=true};
        var old=s with {Units=[body]};
        var interaction=new ActionPlan(Op.Interact,"body",Id:u.Id);
        var fresh=f with {Units=[body]};
        Check(Calls(old,fresh,interaction)==1 && Calls(old,fresh with {Units=[body with {OwnLoot=false}]},interaction)==0,
            "loot ownership changed");
        Console.WriteLine("body owned=1 lost=0");
        var step=new ActionPlan(Op.Walk,"position",action.Quest,u.Id,f.Pos.Toward(u.Pos,1.2f)){HuntApproach=true};
        int moves=Calls(s,f,step),overspend=Calls(s,cases["cost"],step);
        Console.WriteLine($"approach unchanged={moves} costChanged={overspend}");
        if(moves!=1 || overspend!=0)errors.Add("changed approach budget");
    }
    private static void DefendFresh(Snapshot s,ActionPlan action,List<string> errors)
    {
        var enemy=s.Units.Single() with {Attacker=true,Hostile=true,Free=false};
        var f=s with {Seq=2,Time=1.2,Units=[enemy]};
        foreach(var combat in new[]{false,true})
        {
            var d=Start(s,748);
            var prior=d.Step(s);
            var hit=f with {Combat=combat,Last=new(s.Seq,prior,"stale",1.12)};
            var reply=d.Step(hit);
            var final=hit with {Seq=3,Time=1.3};
            int old=Calls(s,hit,action);
            int sent=reply.Op is Op.Cast or Op.Focus or Op.Melee && FieldSafety.Allowed(hit,reply)?Calls(hit,final,reply):0;
            Console.WriteLine($"M01-05 combat={combat} prior={old} response={reply.Op} defensive={reply.Forecast==null} fresh={sent}");
            if(old!=0 || reply.Forecast!=null || sent!=1 || reply.Id!=enemy.Id)errors.Add("defense "+combat);
            var helper=enemy with {Id=enemy.Id+200,Entry=enemy.Entry+1};
            var damage=new ActionPlan(Op.Cast,"fresh retaliation",Id:enemy.Id,Spell:action.Spell);
            foreach(var op in new[]{Op.Cast,Op.Melee,Op.Focus})
                if(Calls(s,hit,damage with {Op=op})!=0)errors.Add("unplanned retaliation "+op);
            if(Calls(s,hit,action with {Op=Op.Melee})!=0)errors.Add("invalid melee opener");
            if(Calls(hit,final,damage)!=1) errors.Add("no fresh damage");
            if(Calls(hit,final with {Units=[enemy,helper]},damage)!=0) errors.Add("late helper");
            if(Calls(hit,final with {Units=[enemy with {Attacker=false}]},damage)!=0)errors.Add("lost attacker");
            if(Calls(hit,final with {Units=[enemy with {Sight=false}]},damage)!=0)errors.Add("lost sight");
        }
    }
    private static void OneSender(Snapshot s,ActionPlan action,List<string> errors)
    {
        var f=s with {Seq=2,Time=1.1};
        var answer=new Answer(1,action,0);
        var key=Guid.NewGuid().ToString("N");
        using var lane=new ExecutionLane(key);
        bool rejected=false;
        try {using var other=new ExecutionLane(key);}
        catch(InvalidOperationException){rejected=true;}
        int calls=0;
        string Send(ActionPlan a){calls++;return "cast";}
        var one=lane.Run(s,f,answer,100,false,Send);
        var twice=lane.Run(s,f,answer,100,false,Send);
        Console.WriteLine($"M01-06 exclusive={rejected} duplicate sends={calls}");
        if(!rejected || !one.Issued || twice.Issued || calls!=1)errors.Add("duplicate");
        using var stop=new ExecutionLane(Guid.NewGuid().ToString("N"));
        bool cancelled=false;
        calls=0;
        var result=stop.Run(s,f,answer,100,false,Send,()=>{cancelled=true;return f.Time;},cancelled:()=>cancelled);
        Console.WriteLine($"stop during clock={result.Effect} sends={calls}");
        if(result.Effect!="stopped" || calls!=0)errors.Add("stop gap");
        if(stop.Run(s,f,answer,100,false,Send).Effect!="stopped" || calls!=0)errors.Add("unlatched stop");
        using var current=new ExecutionLane(Guid.NewGuid().ToString("N"),"present");
        calls=0;
        var foreign=current.Run(s,f,answer with {Run="earlier"},100,false,Send);
        var same=current.Run(s,f,answer with {Run="present"},100,false,Send);
        Console.WriteLine($"earlier={foreign.Effect} present={same.Effect} sends={calls}");
        if(foreign.Effect!="stale" || !same.Issued || calls!=1)errors.Add("wrong session");
        using var wait=new ExecutionLane(Guid.NewGuid().ToString("N"));
        calls=0;
        int probes=0;
        var delayed=wait.Run(s,f,answer,100,false,Send,()=>s.Time+(probes>=2?.31:.1),
            cancelled:()=>{probes++;return false;});
        Console.WriteLine($"stop probe age={delayed.AgeMs:f0}ms value={delayed.Effect} sends={calls}");
        if(delayed.Effect!="stale" || calls!=0)errors.Add("slow final veto");
    }
    private static void LimitedPreparation(Snapshot s,List<string> errors)
    {
        var d=Start(s,748);
        var a=d.Step(s);
        int casts=0;
        string[] outcomes=["face","target","held","stale"];
        for(int i=1;i<=4;i++)
        {
            var receipt=new Receipt(i,a,outcomes[i-1],s.Time+(i-1)*1.6+.05);
            Check(!receipt.Issued,"preparation counted as sent");
            var previous=a;
            a=d.Step(s with {Seq=i+1,Time=s.Time+1.6*i,Last=receipt});
            if(a.Op==Op.Cast)casts++;
            if(i<=3 && (a.Op!=Op.Cast || ReferenceEquals(previous,a)))errors.Add("new proposal "+i);
        }
        Console.WriteLine($"wall budget 6.4s retries={casts} final={a.Op}");
        if(casts!=3 || a.Op==Op.Cast)errors.Add("restarted preparation");
    }
    internal static void DispatchChecks()
    {
        Pilot.UseLocalIndex();
        var seed=Scene(748,761,false).Observe(0);
        var s=seed with {Seq=1,Time=1,Hp=87,Units=[seed.Units.Single(x=>x.Entry==2969)]};
        var action=Start(s,748).Step(s);
        Check(action is {Op:Op.Cast,Forecast:not null} && FieldSafety.Allowed(s,action),"87% solo fixture "+action.Reason);
        var errors=new List<string>();
        ChangedOpening(s,action,errors);
        DefendFresh(s,action,errors);
        OneSender(s,action,errors);
        LimitedPreparation(s,errors);
        Check(errors.Count==0,string.Join(", ",errors));
    }
}

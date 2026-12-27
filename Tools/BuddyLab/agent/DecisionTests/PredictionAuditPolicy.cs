using System.Text.Json;

internal static partial class PredictionAudit
{
    // Callers have already filtered the candidate set. Measure the actual
    // returned index, not just the network's preferred label in the trace.
    private static void Compare(Snapshot frame,NeuralPolicy policy,string domain,
        DecisionOption first,DecisionOption other,bool enabled,int expected)
    {
        DecisionOption[] options=[first,other];
        string[] names=["rule","other"];
        int Pick()=>policy.Pick(frame,domain,options,names);
        int result=Pick();
        var info=policy.Trace;
        Require(info.Enabled==enabled && result==expected && info.Gate==(enabled?"changed":"shadow"),
            $"{domain} gate={info.Gate} choice={result} scores={info.Baseline}/{info.Best}");
        if(enabled)
            Require(policy.Pick(frame,domain,options,names,[0,double.PositiveInfinity])==0 &&
                policy.Trace.Gate=="risk","A vetoed alternative won");
        Console.WriteLine($"M08 {domain} gate={info.Gate} preference={info.Selected} returned={names[result]} " +
            $"scores={info.Baseline}/{info.Best}");
        Time("pick."+domain,Pick);
    }

    private static void FieldChoices(Snapshot frame,NeuralPolicy policy)
    {
        var baseline=frame.Units[0] with {Health=20,Hp=30,Hostile=false};
        var second=frame.Units[0] with {Id=2,Hostile=false,Pos=Origin with {X=Origin.X-22}};
        var s=frame with {Units=[baseline,second]};
        var memory=CombatExperience.Empty();
        var context=new DecisionContext(s,Quest,null);
        var a=context.Describe(TaskChoice.Hunt,Quest,baseline);
        var b=context.Describe(TaskChoice.Hunt,Quest,second);
        Compare(s,policy,"target",a,b,true,1);
        Compare(s,policy,"route",a,b,false,0);
        Require(policy.StrategyScore("hunt",b)!=null && policy.StrategyScore("route",b)==null,
            "Disabled domain exposed to a strategy option");
        Actor Pick(Snapshot f)=>policy.Target(f,f.Units[0],f.Units,[Quest],Quest,null,memory);
        var near=s with {Units=[baseline with {Hostile=true},second]};
        Require(Pick(s)==second && Pick(s with {Units=[baseline,second with {Elite=true}]})==baseline &&
            Pick(s with {Combat=true})==baseline && Pick(near)==near.Units[0],"Target candidate filter");
        Time("target.filtered",()=>Pick(s));
        var floor=new Terrain(Paths.Maps,s.Pos,baseline.Pos,s.Map);
        Routes(s,policy,floor,memory);
        NativeProfile(frame,floor);
        QuestChoices(frame,baseline,second,policy,memory);
    }

    private static void QuestChoices(Snapshot frame,Actor baseline,Actor second,NeuralPolicy policy,CombatExperience memory)
    {
        // The two neutral targets have equal travel cost and distinct quests.
        // The same caller must choose an eligible target with no policy too.
        const int other=749;
        var full=second with {Entry=2960};
        var task=frame.Work![0] with {Quest=other,Creatures=[full.Entry],Sites=[full.Pos]};
        var both=frame with {Journal=[..frame.Journal!,new(other,Stage.Active)],Work=[..frame.Work,task],
            Units=[baseline,full]};
        var tasks=new DecisionContext(both,0,null);
        var hunt=tasks.Describe(TaskChoice.Hunt,other,full);
        Compare(both,policy,"quest",tasks.Describe(TaskChoice.Hunt,Quest,baseline),hunt,true,1);
        var planner=new IntentPlanner(false,false,memory);
        var travel=new Travel(true);
        int Choose(NeuralPolicy? nn)=>QuestRanking.Choose(both,[Quest,other],travel,planner,neural:nn).quest;
        int local=Choose(null),active=Choose(policy);
        Require(local==Quest && active==other,$"Quest ranking {local}->{active}");
        Console.WriteLine($"M08 QuestRanking no_policy={local} active={active} target_change=True elite_or_neighbor=rule");
        Time("quest.off",()=>Choose(null));
        Time("quest.active",()=>Choose(policy));
        Require(policy.Pick(both,"quest",[tasks.Describe(TaskChoice.Gather,other),hunt],["gather","hunt"])==0 &&
            policy.Trace.Gate=="unsupported-baseline","Unsupported gathering choice reordered");
    }

    private static void Routes(Snapshot s,NeuralPolicy policy,Terrain floor,CombatExperience memory)
    {
        // Synthetic equal-cost courses. No navigation or movement is requested.
        Course CourseFor(Actor u)=>new(new(Job.Hunt,Quest,u.Pos,u.Id,"hunt"+u.Id,3.5f),
            new([s.Pos,u.Pos],22,1,1,0,0),22);
        var paths=s.Units.Select(CourseFor).ToArray();
        var original=paths[0];
        var route=policy.Route(s,original,paths,floor);
        Require(route==original && policy.Trace is {Domain:"route",Enabled:false,Gate:"shadow"},"Route gate");
        var approach=policy.Approach(s,route,paths,floor,memory);
        Require(policy.Trace is {Domain:"target",Enabled:true} && paths.Contains(approach) &&
            approach.Goal.Id.ToString()==policy.Trace.Selected,"Approach domain");
        Console.WriteLine($"M08 route_change={route!=original} approach_domain=target approach_change={approach!=route}");
        Time("route.filtered",()=>policy.Route(s,original,paths,floor));
        Time("approach.filtered",()=>policy.Approach(s,route,paths,floor,memory));
    }

    private static void NativeProfile(Snapshot s,Terrain floor)
    {
        var mob=s.Units[0];
        var available=NativeRisk.At(s,mob,floor)??throw new InvalidDataException("Missing native probe");
        Require(available is {Risk:>=0 and <=1,Win:>=0 and <=1,ContextRisk:>=0 and <=1,ContextWin:>=0 and <=1}
            && NativeRisk.At(s,mob,null)==null && NativeRisk.At(s with {Level=5},mob,floor)==null,
            "Native risk must abstain without geometry or outside its level range");
        var option=new DecisionContext(s,Quest,floor).Describe(TaskChoice.Hunt,Quest,mob);
        Require(option.Legacy==available && option.X[27]==1 &&
            new DecisionContext(s,Quest,null).Describe(TaskChoice.Hunt,Quest,mob).X[27]==0,
            "No estimate was presented as observed risk");
        Console.WriteLine($"M08 native mesh=True risk={available.Risk:F5} win={available.Win:F5} missing=abstain");
        Time("risk.mesh",()=>NativeRisk.At(s,mob,floor));
        Time("risk.missing",()=>NativeRisk.At(s,mob,null));
    }

    private static void Recovery(Snapshot frame,NeuralPolicy policy)
    {
        var s=frame with {Units=[frame.Units[0] with {Hostile=false}],Work=[frame.Work![0] with {Sites=[]}]};
        var x=RecoveryFeatures.Of(s,Quest);
        RecoveryOption[] choices=[RecoveryOption.Reassess,RecoveryOption.RetryRoute];
        var archive=JsonSerializer.Deserialize<RecoveryArchive>(File.ReadAllBytes(RecoveryModel.PathName));
        var score=RecoveryModel.Validate(archive,out var train);
        var decision=RecoveryModel.Choose(s,Quest,choices,out _);
        Require(score.Pass && RecoveryModel.Eligible(s) && RecoveryModel.Rank(x,choices,train,out _)==decision &&
            RecoveryModel.Rank(x,choices,[],out _)==choices[0] &&
            RecoveryModel.Choose(Attacked(s),Quest,choices,out _)==choices[0],"Recovery validation or fallback");
        Console.WriteLine($"M08 recovery local={decision} no_history={choices[0]} train={train.Length} " +
            $"test={score.Examples} supported={score.Supported} groups={score.Sessions} " +
            $"brier={score.Baseline:F5}->{score.Brier:F5}");
        Time("recovery.choose",()=>RecoveryModel.Choose(s,Quest,choices,out _));
        Compare(s,policy,"recovery",DecisionContext.Recovery(x,choices[0]),DecisionContext.Recovery(x,choices[1]),true,1);
        var ranked=choices.OrderByDescending(c=>c==decision).ToArray();
        int index=policy.Pick(s,"recovery",ranked.Select(c=>DecisionContext.Recovery(x,c)).ToArray(),
            ranked.Select(c=>c.ToString()).ToArray());
        Require(decision==RecoveryOption.RetryRoute && index==0,"Policy changed the archive's selected retry");
        Console.WriteLine($"M08 recovery after_local={ranked[index]} neural_change={index!=0}");
    }

    private static void Tactics(Snapshot frame,NeuralPolicy policy)
    {
        var learning=new FieldLearning(null,testing:true);
        var life=frame.Vitals!;
        var moon=new Ability(8921,8921,14,0,30,RequiredForm:0);
        var s=Attacked(frame) with {Mana=76,Vitals=life with {Mana=114,Skills=[..life.Skills,moon]},
            Units=[frame.Units[0] with {Attacker=true,Hp=73,Health=87}]};
        var rule=new ActionPlan(Op.Cast,"rule",Id:s.Target,Spell:moon.Rank);
        var window=TacticWindow.Open(s,rule)??throw new InvalidDataException("Missing tactical window");
        var context=new DecisionContext(s,0,null);
        Compare(s,policy,"combat",context.Spell(rule),context.Spell(window.Other),false,0);
        Require(new TacticModel([]).Decide(window.State)=="unknown" && learning.Neural==null &&
            learning.Select(s with {Hp=45},rule)==rule,"Unavailable tactic or closed window changed action");
        var chosen=learning.Select(s,rule);
        var trace=learning.Describe([]);
        Require(trace is {PaceSamples:>0,Tactics:>0,Choice:"weak"} && chosen==rule &&
            FieldSafety.Allowed(s,chosen) && learning.Select(s,rule)==rule,"Uncalibrated or repeated substitution");
        var strategy=learning.Strategy??throw new InvalidDataException("Missing campaign calibration");
        var change=strategy.FieldCost(frame.Zone,s.Units[0].Entry,1,2);
        Require(change==-30 && strategy.FieldCost(frame.Zone,s.Units[0].Entry,-1,2)==0,"Pace adjustment");
        Console.WriteLine($"M08 local pace={trace.PaceSamples} field_cost_delta={change:F2} tactics={trace.Tactics} " +
            $"choice={trace.Choice} spell={rule.Spell}->{chosen.Spell} absent=unknown");
        Time("learning.select",()=>learning.Select(s,rule),()=>learning.Select(frame,rule));
        // The calibrated intervention is separate from the disabled combat
        // network. A second spell in the same encounter cannot be substituted.
        learning.Select(frame,rule);
        var ready=s with {Level=10,Mana=80,Vitals=life with {Mana=120,
            Skills=[..life.Skills,moon with {Rank=8924,Cost=27}]},
            Units=[s.Units[0] with {Entry=2960,Level=9,Hp=79,Health=138,Pos=Origin with {X=Origin.X+26}}]};
        var instant=rule with {Spell=8924};
        var changed=learning.Select(ready,instant);
        var proof=learning.Describe([]);
        Require(proof.Choice=="switch" && changed is {Op:Op.Cast,Spell:5177} && changed.Id==instant.Id &&
            FieldSafety.Allowed(ready,changed) && learning.Select(ready,instant)==instant,
            $"Tactical alternate {proof.Choice}/{changed.Spell}");
        Console.WriteLine($"M08 tactical switch={instant.Spell}->{changed.Spell} same_target=True second=rule");
    }
}

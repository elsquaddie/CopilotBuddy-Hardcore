using System.Globalization;
using System.Text.Json;

[assembly:System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]

if(args is ["--f21-defense"]) { DefenseTrials.Run(); return; }
if(args is ["--f21-passage"]) { PassageRiskTests.Run(); return; }
if(args is ["--f21-objects"]) { QuestObjectTests.Run(); return; }
if(args is ["--local-services"])
{
    ServiceJourneys.Run();
    LocalServiceTests.Run();
    return;
}

if(args is ["--shadow-check"])
{
    ShadowAdviceTests.Run();
    ShadowReplayTests.Run();
    ManualSessionTests.Run();
    Console.WriteLine("F2 shadow checks passed");
    return;
}

if(args is ["--manual-session",var sessionFile])
{
    try { ManualSession.Run(sessionFile); }
    catch(Exception error) when(error is not OutOfMemoryException)
    {
        Console.Error.WriteLine("F2 manual session unavailable or invalid");
        Environment.ExitCode=1;
    }
    return;
}

if(args is ["--shadow-replay",..var sources])
{
    ShadowReplay.Run(sources);
    return;
}

if(args is ["--group-trials",var startSeed,..var forks])
{
    GroupTrials.Run(int.Parse(startSeed,CultureInfo.InvariantCulture),forks);
    return;
}

if(args is ["--pressure"])
{
    PressureTests.Run();
    return;
}

if(args is ["--field-check"])
{
    FieldReplayTests.Run();
    FieldForecastTests.Run();
    return;
}

if(args is ["--field-replay",..var recordings])
{
    FieldReplay.Run(recordings);
    return;
}

if(args is ["--economy-replay",..var stockLogs])
{
    EconomyReplay.Run(stockLogs);
    return;
}

if(args is ["--growth-replay",..var growthLogs])
{
    GrowthReplay.Run(growthLogs);
    return;
}

if(args is ["--strategy"])
{
    StrategyTests.Run();
    return;
}

if(args is ["--tactics"])
{
    TacticTests.Run();
    return;
}

if(args is ["--advisor"])
{
    AdvisorCasesTests.Run();
    AdvisorOptionsTests.Run();
    AdvisorReplayTests.Run();
    Console.WriteLine("Advisor checks passed");
    return;
}

if(args is ["--campaign"])
{
    CampaignExperienceTests.Run();
    CampaignLootTests.Run();
    CampaignAreasTests.Run();
    CampaignStatsTests.Run();
    CampaignTests.Run();
    return;
}

if(args is ["--growth"])
{
    StudyPlanTests.Run();
    HomeChoiceTests.Run();
    GrowthTests.Run();
    Console.WriteLine("D4 study, home and service checks passed");
    return;
}

if(args is ["--economy"])
{
    EconomyTests.Run();
    ItemPolicyTests.Run();
    BagBudgetTests.Run();
    return;
}

if(args is ["--district"])
{
    QuestEligibilityTests.Run();
    QuestApproachTests.Run();
    QuestDistrictTests.Run();
    return;
}

if(args is ["--quest-replay",..var fields])
{
    QuestReplay.Run(fields);
    return;
}

if(args is ["--intent"])
{
    IntentChoicesTests.Run();
    IntentJournalTests.Run();
    IntentSessionTests.Run();
    return;
}

if(args is ["--intent-replay",..var archives])
{
    IntentReplay.Run(archives);
    return;
}

if(args is ["--scene",var width,var height,var rate])
{
    VisionReplay.Run(Console.OpenStandardInput(),int.Parse(width,CultureInfo.InvariantCulture),
        int.Parse(height,CultureInfo.InvariantCulture),int.Parse(rate,CultureInfo.InvariantCulture));
    return;
}

static void Check(bool ok,string description)
{
    if(!ok) throw new InvalidOperationException(description);
}

int cases=0;
foreach(var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory,"cases.tsv")))
{
    if(line.StartsWith('#') || line.Length==0) continue;
    var t=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
    bool Bit(int n)=>int.Parse(t[n],CultureInfo.InvariantCulture)==1;
    var gate=DecisionV2.Gate(double.Parse(t[0],CultureInfo.InvariantCulture),Bit(1),Bit(2),Bit(3),Bit(4),Bit(5));
    var result=DecisionV2.Resolve(gate,Bit(6),Bit(7),Bit(8),(Failure)int.Parse(t[9]));
    Check(gate==t[10] && result==t[11],line);
    cases++;
}
Check(cases>=16 && DecisionV2.Gate(double.NaN,true)=="stale","fixture coverage and invalid age");

// The real policy sees a rejected action, then makes a new choice on the second frame.
var old=JsonSerializer.Deserialize<Snapshot>("""{"Seq":1,"Time":0,"Units":[],"Ui":{}}""")!;
Check(old.Vitals==null && old.Form==null && old.Last==null,"legacy record");
var pos=Pilot.Origin;
var life=new Vital(160,200,[new(774,1058,40,0,40),new(5185,5186,55,2000,40)],false,false,false,0,false);
var first=old with {Pos=pos,Time=1,Vitals=life,Level=10,Hp=65,Form=0};
var newer=first with {Seq=2,Time=1.3,Hp=50};
var decision=new Druid();
var action=decision.Recover(first,false)!;
int sent=0;
string Send(ActionPlan a) {sent++;return "heal";}
using var lane=new ExecutionLane(Guid.NewGuid().ToString("N"));
var stale=lane.Run(first,newer,new Answer(first.Seq,action,1),300,false,Send);
Check(stale.Effect=="stale" && !stale.Issued && sent==0,"stale must not reach adapter");
decision.Sent(newer,stale);
var replanned=decision.Recover(newer,false)!;
Check(replanned.Spell!=action.Spell,"selected using new health");
var changed=newer with {Seq=3,Time=1.32};
var fresh=lane.Run(newer,changed,new Answer(newer.Seq,replanned,1),20,false,Send);
Check(sent==1 && fresh.Issued,"fresh passes once");
var effects=new EffectLedger();
effects.Start(fresh,changed);
Check(!effects.Observe(changed).Any(),"same frame is no effect");
Check(!effects.Observe(changed with {Seq=4,Time=1.35,Hp=55}).Any(),"hp change alone is not proof");
var heal=SpellSignal.Decode([0d,"SPELL_HEAL","0x01","",0d,"0x01","",0d,5186d,"",0d,45d],1);
Check(heal!=null,"captured own rank");
var resultFrame=changed with {Seq=5,Time=1.41,Signals=[heal!]};
Check(effects.Observe(resultFrame).Single().Result=="confirmed","rank-matched heal readback");
Check(!effects.Observe(resultFrame).Any(),"no double count");
var target=new Actor(71,1,pos,Attacker:true);
var before=first with {Units=[target],Combat=true,Vitals=life with {Skills=[new(339,1062,30,1500,30)]}};
var roots=new ActionPlan(Op.Cast,"control",Id:71,Spell:1062);
var cast=new Receipt(1,roots,"cast",before.Time);
effects.Start(cast,before);
var wrong=before with {Seq=2,Time=1.2,Signals=[new(1062,72,"immune")]};
Check(!effects.Observe(wrong).Any(),"wrong target");
Check(effects.Observe(wrong with {Seq=3,Time=1.3,Signals=[new(1062,71,"resisted")]}).Single().Result=="resisted","resist");
effects.Start(cast,before);
Check(effects.Observe(wrong with {Units=[target with {Rooted=true}]}).Single().Result=="confirmed","root readback");
var info=DecisionV2.Describe(before,cast,"run","hero",22);
var json=JsonSerializer.SerializeToElement(info);
Check(json.GetProperty("rank_spell_id").GetInt32()==1062 && json.GetProperty("spell_id").GetInt32()==339 &&
    json.GetProperty("target_id").GetString()=="71" && json.GetProperty("cost").GetInt32()==30,"stable rank and target");
var swapped=before with {Seq=2,Time=1.05,Units=[target with {Id=72}]};
Check(lane.Run(before,swapped,new(1,roots,0),50,false,Send).Effect=="stale" && sent==1,"target lost");
Check(lane.Run(newer,changed,new(1,replanned,1),20,false,Send).Effect=="stale" && sent==1,"sequence mismatch");
var key=Guid.NewGuid().ToString("N");
using(var exclusive=new ExecutionLane(key))
{
    bool rejected=false;
    try {using var duplicate=new ExecutionLane(key);}
    catch(InvalidOperationException){rejected=true;}
    Check(rejected,"second executor");
}
using var next=new ExecutionLane(key);
lane.Dispose();
Check(lane.Run(newer,changed,new(2,replanned,1),20,false,Send).Effect=="stopped" && sent==1,"stop");


// Invalidate at the final gate, even if work before dispatch was timely.
Check(next.Run(newer,changed,new(2,replanned,1),20,false,Send,()=>1.6).Effect=="stale" && sent==1,"late dispatch");
var wrongForm=changed with {Form=1};
Check(next.Run(newer,wrongForm,new(2,replanned,1),20,false,Send).Effect=="stale","form changed");
var cooldown=changed with {Vitals=life with {Skills=[new(5185,5186,55,2000,40,RequiredForm:0,CooldownMs:1200,CooldownAt:1.3)]}};
Check(next.Run(newer,cooldown,new(2,replanned,1),20,false,Send).Effect=="cooldown" && sent==1,"cooldown not ready");
Check(DecisionV2.Outcome(fresh with {Effect="cast-rejected"})=="rejected","adapter rejected");
Check(DecisionV2.Outcome(fresh with {Effect="no_los"})=="no_los","lost sight");
Check(DecisionV2.Outcome(fresh with {Effect="blocked"})=="obstacle","path blocked");
Check(DecisionV2.Outcome(fresh with {Effect="held"})=="dropped","command dropped");
effects.Start(cast,before);
Check(effects.Observe(before with {Seq=4,Time=8,Units=[target with {Rooted=true}]}).Single().Result=="unknown","late effect");
effects.Start(cast,before);
Check(effects.End("disconnected").Single().Result=="disconnected","connection lost");
object[] combat=[0d,"SPELL_MISSED","0x01","",0d,"0x47","",0d,1062d,"",0d,"IMMUNE"];
Check(SpellSignal.Decode(combat,1)==new SpellSignal(1062,71,"immune"),"observed immunity");
Check(SpellSignal.Decode(combat,2)==null && SpellSignal.Decode([],1)==null,"unrelated source and malformed row");
combat[1]="SPELL_INTERRUPT";combat[11]=5186d;
Check(SpellSignal.Decode(combat,71)==new SpellSignal(5186,null,"interrupted"),"interrupted player cast");


Check(ControlTicket.Parse("abc 42 1001 stop 180","abc",42,1000)?.Name=="stop","stop ticket");
Check(ControlTicket.Parse("abc 42 1001 stop 180","other",42,1000)==null,"wrong owner");
Check(ControlTicket.Parse("abc 42 999 stop 180","abc",42,1000)==null,"expired request");
Check(next.Run(newer,changed,new(2,replanned,1),20,true,Send).Effect=="stale" && sent==1,"suspended");
Check(next.Run(newer,changed with {Time=double.NaN},new(2,replanned,1),20,false,Send).Effect=="stale","invalid telemetry");
Check(next.Run(newer,changed,new(2,replanned,1),20,false,Send,preview:true).Effect=="preview" && sent==1,"preview");
Check(next.Run(newer,changed,new(2,replanned,1),20,false,Send,()=>1.32,cancelled:()=>true).Effect=="stopped" && sent==1,"stop before physical send");

foreach(string path in args)
{
    int frames=0,commands=0,confirmed=0;
    var history=new EffectLedger();
    foreach(string line in File.ReadLines(path).Take(2000))
    {
        using var doc=JsonDocument.Parse(line);
        var f=doc.RootElement.GetProperty("frame").Deserialize<Snapshot>()!;
        Check(f.Form==null && f.Signals==null,"absent legacy telemetry");
        frames++;
        confirmed+=history.Observe(f).Count(row=>row.Result=="confirmed");
        if(f.Last is {Issued:true} r){history.Start(r,f);commands++;}
    }
    Console.WriteLine($"{Path.GetFileName(path)} legacy_frames={frames}, issued_receipts={commands}, observed_transitions={confirmed}");
}

Console.WriteLine($"C# v{DecisionV2.Schema} cases={cases}, stale={action.Spell}, recomputed={replanned.Spell}, sent={sent}, effect=confirmed, exclusive+stop=ok");

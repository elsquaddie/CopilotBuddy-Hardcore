using System.Globalization;
using System.Text.Json;

[assembly:System.Runtime.Versioning.SupportedOSPlatform("windows10.0.19041")]

if(args is ["--recipe-trip"]) { RecipeTripTests.Run(); Console.WriteLine("PASS recipe spending and service trips"); return; }
if(args is ["--bridge-runup",var jumpPath]) { JumpApproachTests.Run(jumpPath); return; }
if(args is ["--localized-lesson",var lessonsPath]) { LocalizedLessonTests.Run(lessonsPath); return; }
if(args is ["--blocked-delivery",var passagePath]) { BlockedDeliveryTests.Run(passagePath); return; }
if(args is ["--camp-delivery",var campPath]) { CampDeliveryTests.Run(campPath); return; }
if(args is ["--delivery-turn"]) { DeliveryTurnTests.Run(); Console.WriteLine("PASS delivery turns"); return; }
if(args is ["--moving-goal"]) { MovingGoalTests.Run(); Console.WriteLine("PASS moving target"); return; }
if(args is ["--finish-contact",var contactPath]) { FinishContactTests.Run(contactPath); return; }
if(args is ["--route-blocker"]) { RouteBlockerTests.Run(); Console.WriteLine("PASS road contact, cast, safety, retained quest"); return; }
if(args is ["--bridge-replan",var bridgeCases]) { BridgeReplanTests.Run(bridgeCases); return; }
if(args is ["--live-offer"]) { LiveOfferTests.Run(); return; }
if(args is ["--jump-lifecycle"]) { JumpLifecycleTests.Run(); return; }
if(args is ["--object-offer"]) { ObjectOfferTests.Run(); return; }
if(args is ["--side-delivery"]) { SideDeliveryTests.Run(); Console.WriteLine("PASS delivery loops, different route, combat and ordinary detour"); return; }
if(args is ["--road-work",var casesPath]) { RoadWorkTests.Run(casesPath); return; }
if(args is ["--m08-audit"]) { PredictionAudit.Run(); return; }
if(args is ["--m08-extract"]) { DurationArchive.Run(); return; }
if(args is ["--m08-trials"]) { DurationTrial.Generate(); return; }
if(args is ["--m08-journeys"]) { DurationTrial.Compare(); return; }
if(args is ["--m08-contract"]) { DurationProof.Contract(); return; }
if(args is ["--m08-fit"]) { DurationBench.FitTrial(); return; }
if(args is ["--m08-evaluate"]) { DurationBench.Evaluate(); return; }
if(args is ["--m08-safety"]) { DurationBench.Safety(); return; }
if(args is ["--m08-fallback"]) { DurationTrial.Fallback(); return; }
if(args is ["--m02-claims"]) { OverlapProof.Claims(); return; }
if(args is ["--m01-last-stop"]) { OverlapProof.LastStop(); return; }
if(args is ["--m01-dispatch"]) { AutoTargets.DispatchChecks(); return; }
if(args is ["--m06-terrain"]) { TripTerrainTests.Run(); return; }
if(args is ["--m06-transport"]) { TripTransportTests.Run(); return; }
if(args is ["--m06-routes"]) { ExpeditionTests.Routes(); return; }
if(args is ["--m06-resume"]) { ExpeditionTests.Resume(); return; }
if(args is ["--m06-repair"]) { ExpeditionTests.Repair(); return; }
if(args is ["--m06-cancel"]) { ExpeditionTests.Cancel(); return; }
if(args is ["--m06-catalog"]) { TripCatalogTests.Run(); return; }
if(args is ["--m06-compat"]) { TripCompatibilityTests.Run(); return; }
if(args is ["--m06-supply"]) { TripServiceTests.Run(); return; }
if(args is ["--m06-methods"]) { ExpeditionTests.Methods(); return; }
if(args is ["--m06-dialog"]) { ExpeditionTests.Dialog(); return; }
if(args is ["--m07-observation"]) { Environment.ExitCode=LessonIdentityTests.Run(); return; }
if(args is ["--m07-reserve"]) { TradeReserveTests.Run(); return; }
if(args is ["--m07-graph"]) { Environment.ExitCode=TradeGraphTests.Run(); return; }
if(args is ["--m07-cycle"]) { ExpeditionTests.TradeCycle(); return; }
if(args is ["--m07-recovery"]) { ExpeditionTests.TradeRecovery(); return; }
if(args is ["--m07-interrupt"]) { ExpeditionTests.TradeInterrupted(); return; }
if(args is ["--m07-proof"]) { ExpeditionTests.TradeProof(); return; }
if(args is ["--m05-profiles"]) { CombatProfileTests.Run(); return; }
if(args is ["--m05-profiles-build"]) { CombatProfileTests.Build(); return; }
if(args is ["--m05-native-xp"]) { CombatProfileTests.ExperienceProbe(); return; }
if(args is ["--m05-strict"])
{
    CombatProfileTests.Run();
    AutoPairs.StrictTactics();
    AutoPairs.StrictEscape();
    AutoPairs.SupportBudget();
    GuardTrials.Run();
    FollowupTrials.Run();
    Environment.ExitCode=RotationTests.Run();
    if(Environment.ExitCode==0) Console.WriteLine("PASS M05 strict offline");
    return;
}
if(args is ["--m05-tactics"]) { AutoPairs.StrictTactics(); return; }
if(args is ["--m05-escape"]) { AutoPairs.StrictEscape(); return; }
if(args is ["--m05-follow"]) { FollowupTrials.Run(); return; }
if(args is ["--m05-guards"]) { GuardTrials.Run(); return; }
if(args is ["--m05-fresh"]) { AutoPairs.SupportBudget(); return; }
if(args is ["--m05-rotation"]) { Environment.ExitCode=RotationTests.Run(); return; }
if(args is ["--m04-returns"]) { MemoryReplay.Run(); return; }
if(args is ["--m04-reappear"]) { ObligationTests.Reappear(); return; }
if(args is ["--m04-opening"]) { Pilot.UseLocalIndex(); FieldQuestProgressTests.OpeningAlternatives(); Console.WriteLine("PASS approach, interruption, safe opening"); return; }
if(args is ["--m03-stream"]) { AutoTargets.ProgressStream(); return; }
if(args is ["--m04-save"]) { ResumeTests.Run(); return; }
if(args is ["--m03-budget"]) { StrategicProgressTests.Run(); return; }
if(args is ["--m04-loot"]) { ObligationTests.Run(); return; }
if(args is ["--m03-watch"]) { ReviewProgressTests.Run(); return; }
if(args is ["--m03-camp"])
{
    List<string> errors=[];
    AutoSafetyReplayTests.ReturnFromCamp(errors);
    if(errors.Count>0) throw new InvalidDataException(string.Join(", ",errors));
    return;
}
if(args is ["--m04-cost"]) { EncounterCostTests.Run(); return; }
if(args is ["--m03-route"]) { ProgressArchive.Run(); return; }
if(args is ["--m02-core"]) { EvidenceTests.Run(); return; }
if(args is ["--m02-life"]) { LifeEvidenceTests.Run(); return; }
if(args is ["--m02-audit"]) { ReceiptAudit.Run(); return; }
if(args is ["--m02-archive"]) { FieldReviewTests.Run(); ExperienceQualityTests.Run(); return; }
if(args is ["--m02-ledger"]) { EffectOwnershipTests.Run(); return; }
if(args is ["--m03-defer"]) { DeferralTests.Run(); return; }
if(args is ["--m01-archive"]) { AdmissionArchive.Run(); return; }
if(args is ["--m01-admission"]) { AdmissionTests.Run(); return; }
if(args is ["--m03-service"]) { ServiceProgressTests.Run(); return; }
if(args is ["--m02-queue"]) { TelemetryQueueTests.Run();return; }
if(args is ["--m01-stop"]) { ShutdownTests.Run(); return; }
if(args is ["--m01-pair-limit"]) { Pilot.UseLocalIndex(); AutoPairs.PreparationLimit(); return; }
if(args is ["--m01-defense"])
{
    Pilot.UseLocalIndex();
    var rescueErrors=new List<string>();
    AutoSafetyReplayTests.LastFight(rescueErrors);
    AutoSafetyReplayTests.GuardedSites();
    if(rescueErrors.Count!=0) throw new InvalidDataException(string.Join(", ",rescueErrors));
    return;
}
if(args is ["--m01"])
{
    AutoTargets.DispatchChecks();
    AutoPairs.PreparationLimit();
    AdmissionTests.Run();
    ShutdownTests.Run();
    PressureTests.Run();
    var defenseErrors=new List<string>();
    AutoSafetyReplayTests.LastFight(defenseErrors);
    if(defenseErrors.Count!=0) throw new InvalidOperationException(string.Join(", ",defenseErrors));
    AutoSafetyReplayTests.GuardedSites();
    Console.WriteLine("M01 defense replay + guarded sites OK");
    return;
}

if(args is ["--auto-cycle"])
{
    AutoLoot.Run();
    LootTrial.Run();
    AutoTargets.Run();
    AutoPairs.Run();
    return;
}
if(args is ["--auto-recordings"])
{
    ArchiveReplay.Run();
    AutoTargets.Archive();
    return;
}
if(args is ["--auto-index"]) { WorldCompiler.BuildCombatIndex();return; }
if(args is ["--kit-board"]) { GuardedPriorityRegression.Run();return; }
if(args is ["--kit-review"]) { BuddyLabReview.Run();return; }
if(args is ["--kit-resource"]) { ResourceGuardRegression.Run();return; }
if(args is ["--auto-clear"]) { LootTrial.Run();return; }
if(args is ["--auto-loot"]) { AutoLoot.Run();return; }
if(args is ["--auto-targets"]) { AutoTargets.Run();return; }
if(args is ["--auto-exit"]) { AutoTargets.Archive();return; }
if(args is ["--auto-pairs"]) { AutoPairs.Run();return; }
if(args is ["--r01-pairs"]) { AutoPairs.Diagnose();return; }
if(args is ["--auto-replay"]) { ArchiveReplay.Run();return; }
if(args is ["--m-defense"]) { CombatResponseTests.Run(); return; }
if(args is ["--m-grounds"]) { ExperienceGroundsTests.Run(); return; }
if(args is ["--m-leveling"]) { LevelingTests.Run(); return; }
if(args is ["--guarded-sites"]) { AutoSafetyReplayTests.GuardedSites(); return; }
if(args is ["--m-replay"]) { AutoSafetyReplayTests.Run(); return; }

if(args is ["--f33-auto"] or ["--f33-auto","--recovery"])
{
    RecoveryReview.Run(()=>
    {
        try { if(args.Length>1) RecoveryModelTests.Retrain(); }
        catch(InvalidDataException ex) {Console.WriteLine("Recovery retained: "+ex.Message);}
        NeuralTraining.Fit();
    });
    return;
}
if(args is ["--g-healing"]) { HealingTests.Run(); return; }
if(args is ["--solo-tactics"]) { SoloTacticsTests.Run(); return; }
if(args is ["--spell-lab",var phaseLab,var dirLab,var pathLab,var levelsLab])
{ SpellLab.Run(phaseLab,dirLab,pathLab,int.Parse(levelsLab)); return; }
if(args is ["--spell-fit",var dirFit]) { SpellFit.Train(dirFit); return; }
if(args is ["--tactics-check"]) { TacticsTests.Run(); return; }
if(args is ["--judge-pull",var offersJ,var outputJ]) { JudgePull.Run(offersJ,outputJ); return; }
if(args is ["--judge-pull-check"]) { JudgePullTests.Run(); return; }
if(args is ["--tactics",var phaseT,var folderT,var pathT])
{ SpellLab.Run(phaseT,folderT,pathT,30,tactical:true);return; }
if(args is ["--spell-retry",var sourceLab,var destLab,var modelLab,var replacementLab])
{ SpellLab.Run("test",destLab,modelLab,30,sourceLab,int.Parse(replacementLab)); return; }
if(args is ["--g-shadow"]) { RiskShadow.Run(); return; }
if(args is ["--f33-audit",var recording]) { NeuralAudit.Read(recording); return; }
if(args is ["--service-travel"]) { TravelServiceTests.Run();return; }
if(args is ["--service-receipts"]) { ServiceReceiptTests.Run();return; }
if(args is ["--service-continuity"]) { ServiceContinuityTests.Run();return; }
if(args is ["--service-rest"]) { FieldRestTests.Run();return; }
if(args is ["--passing-targets"]) { PassingTargets.Run();return; }
if(args is ["--assistance"]) { AssistanceTests.Run();return; }
if(args is ["--quest-choice"]) { QuestChoiceTests.Run();return; }
if(args is ["--target-choice"]) { TargetChoiceTests.Run();return; }
if(args is ["--luna-continuity"]) { LunaContinuityTests.Run();return; }
if(args is ["--field-choice"]) { FieldChoiceTests.Run();return; }
if(args is ["--g-luna-replay"]) { FieldChoiceTests.Run(probe:true);return; }
if(args is ["--field-expeditions"]) { FieldChoiceTests.Expeditions();return; }
if(args is ["--f36-loops"]) { LoopTests.Run();return; }
if(args is ["--f36-fallback"]) { FallbackTests.Run();return; }
if(args is ["--f36"]) { FieldContinuityTests.Run();return; }
if(args is ["--f35"]) { StrategyV5Tests.Run();return; }
if(args is ["--f35-probe"]) { StrategyV5Tests.Probe();return; }
if(args is ["--f34"]) { OpenAiStrategyTests.Run();return; }
if(args is ["--f34-probe"]) { await OpenAiStrategyTests.Probe();return; }
if(args is ["--f33"]) { NeuralAudit.Check();return; }
if(args is ["--f33-fit"]) { NeuralTraining.Fit(); return; }
if(args is ["--f33-data"]) { NeuralData.Collect(); return; }
if(args is ["--f33-trials"]) { NeuralTrials.Collect(); return; }
if(args is ["--f32-auto"])
{
    RecoveryReview.Run(RecoveryModelTests.Retrain);
    return;
}
if(args is ["--f32-retrain"]) { RecoveryModelTests.Retrain(); return; }
if(args is ["--f32-model"]) { RecoveryModelTests.Run(); return; }
if(args is ["--f32-quality"]) { ExperienceQualityTests.Run(); return; }
if(args is ["--f32"]) { AutonomyTests.Run(); return; }
if(args is ["--f31-review"]) { FieldReviewTests.Run(); return; }
if(args is ["--f31-quest-progress"]) { FieldQuestProgressTests.Run(); return; }
if(args is ["--f31-travel"]) { TravelStateTests.Run(); return; }
if(args is ["--f31-kitchen"]) { FieldKitchenTests.Run(); return; }
if(args is ["--f31-index"]) { LocalIndexTests.Run(); return; }
if(args is ["--f31-safety"]) { FieldSafetyTests.Run(); return; }
if(args is ["--f31-defense-loss"]) { LostImageTests.Run(); return; }
if(args is ["--f31-player"]) { FieldPlayerTests.Run(); LostImageTests.Run(); return; }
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
effects=new EffectLedger();
effects.Start(cast,before);
var wrong=before with {Seq=2,Time=1.2,Signals=[new(1062,72,"immune")]};
Check(!effects.Observe(wrong).Any(),"wrong target");
Check(effects.Observe(wrong with {Seq=3,Time=1.3,Signals=[new(1062,71,"resisted")]}).Single().Result=="resisted","resist");
effects=new EffectLedger();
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
effects=new EffectLedger();
effects.Start(cast,before);
Check(effects.Observe(before with {Seq=4,Time=8,Units=[target with {Rooted=true}]}).Single().Result=="unknown","late effect");
effects=new EffectLedger();
effects.Start(cast,before);
Check(effects.End("disconnected").Single().Result=="disconnected","connection lost");
object[] combat=[0d,"SPELL_MISSED","0x01","",0d,"0x47","",0d,1062d,"",0d,"IMMUNE"];
Check(SpellSignal.Decode(combat,1)==new SpellSignal(1062,71,"immune"),"observed immunity");
Check(SpellSignal.Decode(combat,2)==null && SpellSignal.Decode([],1)==null,"unrelated source and malformed row");
combat[1]="SPELL_INTERRUPT";combat[11]=5186d;
Check(SpellSignal.Decode(combat,71)==new SpellSignal(5186,null,"interrupted"),"interrupted player cast");

var totals=new CombatTotals()
    .Include([0d,"SWING_DAMAGE","0x02","",0d,"0x01","",0d,42d,-1d],1)
    .Include([0d,"SPELL_DAMAGE","0x02","",0d,"0x01","",0d,1d,"",0d,12d,2d],1)
    .Include([0d,"SPELL_PERIODIC_HEAL","0x01","",0d,"0x01","",0d,774d,"",0d,19d,3d],1)
    .Include([0d,"SPELL_HEAL","0x01","",0d,"0x01","",0d,5185d,"",0d,60d,7d],1);
Check(totals==new CombatTotals(54,2,79,10,2,2),"raw damage, overkill, healing, overheal");
Check(totals.Include([0d,"SPELL_HEAL","0x02","",0d,"0x01","",0d,1d,"",0d,30d,0d],1)
    .Include([0d,"SWING_DAMAGE","0x01","",0d,"0x02","",0d,50d,0d],1)
    .Include([0d,"SWING_DAMAGE","0x02","",0d,"0x01","",0d,3d,15d],1)
    .Include([],1)==totals,"foreign, outgoing or malformed combat values");
var measured=first with {Xp=320,NextXp=410,HealthPoints=87,CombatTotals=totals};
Check(JsonSerializer.Deserialize<Snapshot>(JsonSerializer.Serialize(measured)) is
    {Xp:320,NextXp:410,HealthPoints:87,CombatTotals.HealEvents:2} &&
    old is {Xp:null,NextXp:null,HealthPoints:null,CombatTotals:null},"versioned field measurements");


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
    foreach(string line in FieldReview.Lines(path).Take(2000))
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

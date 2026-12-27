// Link decisions by their source snapshot, never by the frame carrying the reply.
import {inc,round,sample} from './R01Input.mjs';
import {validReadback} from './R01Effect.mjs';
import {isDeepStrictEqual} from 'node:util';

const moduleCounts=()=>({match:0,missing:0,mismatch:0,unchecked:0});
const moduleKey=x=>x?.toLowerCase();
const target=a=>!a.Id||a.Id==='0'?null:String(a.Id);
const self=a=>a.Op==='Heal'||a.Op==='Stomp';
const usable=x=>x&&x!=='offline';
const safeText=x=>typeof x==='string'?x.replace(/[a-f0-9-]{24,}|\d{15,}/gi,'#'):undefined;
const positive=(a,b)=>Number.isFinite(a)&&Number.isFinite(b)&&a>=b?round(a-b):undefined;
const reaction=new Set(['Heal','Stomp','Cast','Melee','Escape','Kite','CloseRange','Potion','Bandage']);
const noLast=new Set(['Wait','Halt','Stop','Done']);
const terms=['Id','Op','Quest','Item','Spell','Reward','Point','Node','LootGuard','GuardedSource',
  'Pack','Sale','Training','Book','Course','Pouch','Merge','JumpExit','Identity','Trade'];

export function initTrace(s,release,trace){
  s.release=release;s.trace=trace;s.actions=[];s.entities=new Map();
  s.report.modules={bridge:moduleCounts(),player:moduleCounts()};
  s.report.integrity={invalid:0,reasons:{},examples:[],unverifiedSelf:0,missingDecision:0,missingFrame:0,
    sequenceBreaks:0,skippedSeq:0,staleAfterSend:0,delayedReceipt:0};
  s.report.threats={observed:0,withoutResponse:0};
}
function checkBuild(actual,expected,pid,schema){
  if(!actual?.Module)return 'missing';
  if(!expected?.Module)return 'unchecked';
  if(moduleKey(actual.Module)!==moduleKey(expected.Module))return 'mismatch';
  if(pid!==actual.Pid||schema!==actual.Schema)return 'mismatch';
  return 'match';
}
function modules(s,row){
  const ref=s.release,counts=s.report.modules;
  const b=checkBuild(row.bridgeBuild,ref?.Bridge,row.hostPid,ref?.Schema);
  inc(counts.bridge,b);
  if(!row.answer)return;
  const p=checkBuild(row.answer.PlayerBuild,ref?.Player,row.playerPid,ref?.Schema);
  inc(counts.player,p);
  return b==='mismatch'||p==='mismatch';
}
function moduleProblem(d,row){
  if(d.schema_version!==3)return;
  if(!d.bridge_mvid||moduleKey(d.bridge_mvid)!==moduleKey(row.bridgeBuild?.Module))return 'bridge_mvid';
  if(!d.player_mvid||moduleKey(d.player_mvid)!==moduleKey(row.answer.PlayerBuild?.Module))return 'player_mvid';
}
function targetProblem(s,d,a){
  if(!self(a))return (d.target_id??null)!==target(a)?'target':undefined;
  if(!usable(d.hero_id)){
    s.report.integrity.unverifiedSelf++;
    return d.target_id?undefined:'self_missing';
  }
  if(d.hero_id!==d.target_id)return 'self_target';
}
function actionProblem(d,a,row){
  if(d.action!==a.Op)return 'operation';
  if(d.adapter!==row.effect)return 'adapter';
  if((d.quest_id??0)!==(a.Quest??0))return 'quest';
  if((d.rank_spell_id??0)!==(a.Spell??0))return 'spell';
  if(usable(row.heroId)&&usable(d.hero_id)&&row.heroId!==d.hero_id)return 'hero';
}
function lastProblem(s,row,a,d){
  if(row.answer.Run!=null&&row.answer.Run!==s.run)return 'reply_session';
  if(noLast.has(a.Op))return;
  const last=row.frame.Last;
  if(!last&&!row.answer.PlayerBuild&&row.answer.Run==null)return;
  if(last?.Seq!==row.answer.Seq||last?.Effect!==row.effect)return 'last_receipt';
  if(d.schema_version===3&&last.At!=null&&last.At*1000!==d.ms)return 'last_receipt';
  if(!last.Command||terms.some(k=>!isDeepStrictEqual(last.Command[k],a[k])))return 'last_receipt';
}
function missingTerm(p,a){
  const price=a.Pack?.Price??a.Training?.Price??a.Book?.Price??a.Course?.Cost??a.Pouch?.Price;
  const terms={operation:a.Op,source:a.GuardedSource,body:a.LootGuard,item:a.Item??0,reward:a.Reward??0,
    rank:a.Spell??0,node:a.Node??0,skill:a.Course?.Skill,lesson:a.Training?.Token,price,
    quantity:a.Pack?.Quantity??a.Sale?.Count,slot:a.Pack?.Slot??a.Sale?.Slot,sale:a.Sale?.Guid};
  return Object.entries(terms).some(([k,v])=>(p[k]??null)!==(v??null));
}
function planProblem(d,a){
  if(d.schema_version!==3)return;
  if(!d.plan||missingTerm(d.plan,a))return 'plan';
  const expected=[a.Identity?.Primary,a.Identity?.Revision,a.Identity?.Episode,a.Identity?.Life,a.Identity?.GuardLife];
  const actual=[d.primary_id,d.objective_revision,d.episode_id,d.life_id,d.guarded_life_id];
  if(actual.some((x,i)=>(x??null)!==(expected[i]??null)))return 'identity';
  if(!isDeepStrictEqual(d.lives??null,a.LifeEvents??null))return 'life';
}
function readbackProblem(d,{frame:f,answer}){
  if(d.sent!==true||d.accepted!==true||d.result!=='pending')return 'effect_without_send';
  const a=answer.Action;
  // Last deliberately points to an earlier command for Halt, Wait, Stop and Done.
  const at=noLast.has(a.Op)?null:f.Last?.At;
  const after=Math.max(f.Time*1000,at==null?d.ms:at*1000);
  for(const e of d.effects){
    if(e.seq!==null&&(!Number.isFinite(f.Time)||!(e.seq>f.Seq&&e.ms>after)))return 'effect_order';
    if(!validReadback(a,e,d.schema_version===2))return 'effect_evidence';
  }
}
function timingProblem(s,d,row){
  if(d.seq>=row.frame.Seq)return 'future_reply';
  if(d.sent&&(!Number.isFinite(d.age_ms)||d.age_ms<0||d.age_ms>250))return 'expired';
  if(d.accepted&&!d.sent)return 'accept_without_send';
  if(!d.effects.length)return;
  const problem=readbackProblem(d,row);
  if(problem)s.index.stats.invalidEffects++;
  return problem;
}
function problems(s,d,row,badModule){
  if(!d){s.report.integrity.missingDecision++;return 'missing_decision'}
  if(d.linked)return 'reused_reply';
  d.linked=true;
  if(badModule)return 'release_mvid';
  const a=row.answer.Action;
  return d.invalid??moduleProblem(d,row)??actionProblem(d,a,row)??targetProblem(s,d,a)??
    timingProblem(s,d,row)??lastProblem(s,row,a,d)??planProblem(d,a);
}
function invalidate(s,t,problem){
  const checks=s.report.integrity;
  checks.invalid++;inc(checks.reasons,problem);
  if(problem==='expired')checks.staleAfterSend++;
  sample(checks.examples,{frame:t.frame,command:t.command,problem});
  t.problem=problem;t.state='unknown';
}
function entity(s,id){
  if(!id||id==='0')return;
  if(!s.entities.has(id))s.entities.set(id,s.entities.size+1);
  return s.entities.get(id);
}
function describeDecision(s,t,d){
  const end=d.effects.at(-1);
  t.reason=safeText(d.reason);t.plan=d.plan?.operation??d.action;t.primary=d.primary_id;
  if(d.plan)t.terms={item:d.plan.item,quantity:d.plan.quantity,price:d.plan.price,rank:d.plan.rank};
  t.revision=d.objective_revision;t.episode=safeText(d.episode_id)??d.episode_id;
  t.life=safeText(d.life_id)??d.life_id;t.phase=d.receipt_phase;
  t.sent=d.sent??null;t.accepted=d.accepted??null;t.dispatch=d.result;
  t.receipt=d.receipt_id?t.command+'/receipt':undefined;t.attempt=d.attempt_id?t.command+'/attempt':undefined;
  if(t.target==='entity')t.entity=entity(s,d.target_id);
  if(d.lives)t.lives=d.lives.map(x=>({entity:entity(s,x.Target),life:x.Life,episode:x.Episode,
    state:x.State,attempt:safeText(x.Attempt),contact:x.Contact,dead:x.Dead,right:x.Right}));
  t.recorded=end?.result??d.result;t.state=t.recorded??'unknown';
  t.quality=d.evidence_quality??(end?'recorded':'unverified');
  if(end){t.effects=d.effects;t.late=end.late;t.observed=end.seq}
  t.ageMs=positive(d.age_ms,0);
  if(t.sent){t.atMs=d.ms;t.receiptMs=positive(d.ms,d.snapshot_ms)}
  if(t.accepted)t.recordedMs=positive(end?.ms,d.ms);
}
function markBoundary(s,t,d){
  const stop=s.index.end?.shutdown?.RequestAtMs;
  if(!Number.isFinite(stop)||!t.sent)return;
  if(d.snapshot_ms>=stop)s.afterStop=(s.afterStop??0)+1;
  else if(d.ms>=stop)s.overlap=(s.overlap??0)+1;
}
function observeThreat(s,row){
  const f=row.frame,active=f.Units.some(u=>u.Attacker&&!u.Dead);
  if(s.threat&&(!active||s.break)){
    if(!s.threat.done)s.report.threats.withoutResponse++;
    s.threat=null;
  }
  if(!active||s.threat)return;
  s.threat={from:f.Seq,ms:f.Time*1000};
  s.report.threats.observed++;
}
function respond(s,t,d){
  const b=s.threat;
  if(!b||b.done||!t.accepted||!reaction.has(t.op)||d.seq<b.from)return;
  t.threatMs=positive(d.ms,b.ms);
  if(t.threatMs!=null)b.done=true;
}
export function traceRow(s,row){
  const {answer,frame:f}=row,a=answer?.Action;
  const badModule=modules(s,row);
  observeThreat(s,row);
  if(!a)return;
  const d=s.index.notes.get(answer.Seq),problem=problems(s,d,row,badModule);
  const t={frame:f.Seq,command:String(answer.Seq),op:a.Op,quest:a.Quest??0,adapter:row.effect,
    target:self(a)?'self':target(a)?'entity':'none',delay:f.Seq-answer.Seq};
  s.actions.push(t);
  if(problem){invalidate(s,t,problem);return t}
  describeDecision(s,t,d);markBoundary(s,t,d);respond(s,t,d);
  if(t.sent&&t.receiptMs>250)s.report.integrity.delayedReceipt++;
  return t;
}

function readShutdown(s){
  const row=s.index.end,stop=row?.shutdown;
  if(!stop||s.cut)return {status:'unknown',parked:false,reason:s.cut?'cutoff':'no_shutdown'};
  const {Status,Source,Error,ReleaseError,RequestAtMs,ReleaseAtMs,ReleaseFinishedMs,
    ClosingAtMs,Releases,Unreleased,Parked,MovementAfter}=stop;
  const b=s.report.modules;
  const modulesValid=!b.bridge.mismatch&&!b.player.mismatch&&
    (!row.bridge_mvid||row.bridge_mvid===s.report.latest.bridgeBuild?.Module)&&
    (!row.player_mvid||!s.report.latest.playerBuild||row.player_mvid===s.report.latest.playerBuild.Module);
  return {status:Status,source:Source,manual:Source==='manual_ticket',error:Error,releaseError:ReleaseError,
    requestAtMs:RequestAtMs,releaseAtMs:ReleaseAtMs,releaseFinishedMs:ReleaseFinishedMs,closingAtMs:ClosingAtMs,
    releases:Releases,unreleased:Unreleased,modulesValid,parked:Parked===true&&modulesValid,movementAfter:MovementAfter??'unknown',
    afterStop:s.afterStop??0,inFlightAtStop:s.overlap??0,telemetry:row.telemetry,lostSignals:row.lost_signals};
}
function percentiles(values){
  values.sort((a,b)=>a-b);
  const at=p=>values[Math.ceil(values.length*p/100)-1]??null;
  return {n:values.length,p50:at(50),p95:at(95),p99:at(99)};
}
function operation(){
  return {rows:0,sent:0,accepted:0,stale:0,lateReplies:0,unknown:0,states:Object.create(null),
    latency:{ageMs:[],receiptMs:[],recordedMs:[],effectMs:[],threatMs:[]}};
}
function countAction(ops,t){
  const op=ops[t.op]??=operation();
  op.rows++;inc(op.states,t.state);
  if(t.sent)op.sent++;
  if(t.accepted)op.accepted++;
  if(t.adapter==='stale')op.stale++;
  if(t.delay>1)op.lateReplies++;
  if(t.state==='unknown'||t.state==='pending')op.unknown++;
  for(const key of Object.keys(op.latency))if(t[key]!=null)op.latency[key].push(t[key]);
}
function missingFrame(s,d){
  s.report.integrity.missingFrame++;
  const t={command:String(d.seq),op:d.action,quest:d.quest_id??0,adapter:d.adapter};
  describeDecision(s,t,d);markBoundary(s,t,d);
  t.state='unknown';t.problem='missing_frame';
  s.actions.push(t);
}
export function finishTrace(s){
  const r=s.report,ops=r.operations=Object.create(null);
  if(s.threat&&!s.threat.done)r.threats.withoutResponse++;
  r.shutdown=readShutdown(s);
  for(const d of s.index.notes.values())if(!d.linked)missingFrame(s,d);
  for(const t of s.actions)countAction(ops,t);
  for(const op of Object.values(ops)){
    for(const [name,values] of Object.entries(op.latency))op.latency[name]=percentiles(values);
    op.staleFraction=op.stale/op.rows;
  }
  if(s.trace)r.trace=s.actions;
  s.actions=null;s.index=null;
}

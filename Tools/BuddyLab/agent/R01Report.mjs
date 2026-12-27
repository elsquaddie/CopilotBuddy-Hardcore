// Read only. From BuddyLab: node agent/R01Report.mjs [--log field-YYYYMMDD-HHMMSS.jsonl] [--through SEQ]
import {createReadStream,existsSync,readFileSync,readdirSync,statSync} from 'node:fs';
import {join} from 'node:path';
import {parseArgs} from 'node:util';
import {createInterface} from 'node:readline';
const {values:args}=parseArgs({options:{root:{type:'string'},log:{type:'string'},through:{type:'string'}}});
const dir=join(args.root??process.env.BUDDYLAB_ROOT??'.','datasets','agent');
const AL='field-20261221-151614.jsonl',endAL=14536;
const isField=name=>/^field-\d{8}-\d{6}\.jsonl$/.test(name);
const files=args.log?[args.log]:readdirSync(dir).filter(isField).sort().reverse();
const limit=Number(args.through??Number.MAX_SAFE_INTEGER);
if(!isField(files[0])||!Number.isSafeInteger(limit)||limit<1)throw Error('Invalid --log or --through');
const round=x=>Math.round(x*100)/100;
const inc=(obj,key,n=1)=>obj[key]=(obj[key]??0)+n;
const parse=line=>JSON.parse(line.replace(/"(Id|LootGuard|LootId|Target)":(\d+)/g,'"$1":"$2"'));
const range=f=>({seq:f.Seq,level:f.Level,hp:f.Hp,time:round(f.Time)});
const bump=(a,v)=>{if(a.length<10)a.push(v)};
const workKey=w=>[w.Quest,w.Item,...w.Item?[]:[...w.Creatures,...w.Objects]].join('/');
const own=u=>u?.Dead&&u.OwnLoot;
const key=(f,id)=>f.Map+'/'+id;
const close=(a,b)=>a.Map===b.Map&&a.Time>=b.Time&&a.Time-b.Time<1;
const increase=(before,after)=>Number.isFinite(before)&&after>before;
const interrupted=(s,f)=>!!s.prev&&!close(f,s.prev);
const moved=f=>f.Moving||f.Casting||f.Combat||f.Bag?.Eating||f.Bag?.Drinking;
const credit=d=>d.xp||d.credits;
const observed=(f,id)=>f.Units.find(u=>u.Id===id);
const overage=(f,answer)=>answer&&f.Seq-answer.Seq>1;
const death=(b,u)=>b.ids.has(u.Id)&&u.Dead;
const maxTime=(obj,from,to)=>{
  const dt=to.Time-from.Time;
  if(dt>obj.seconds)Object.assign(obj,{seconds:round(dt),from:from.Seq,to:to.Seq});
};

// Read a fixed byte range, tolerating only an unfinished trailing line of a growing log.
async function* records(name,stats){
  const path=join(dir,name),size=statSync(path).size;
  if(size===0)return;
  const input=createReadStream(path,{end:size-1});
  const stream=createInterface({input,crlfDelay:Infinity});
  try{
    for await(const line of stream){
      if(!line.endsWith('}')){
        if(!input.readableEnded)throw Error('Incomplete internal row');
        stats.partialTail=true;
        break;
      }
      yield parse(line);
    }
  }finally{input.destroy()}
}
async function decisionIndex(run,limit){
  if(!/^[a-f0-9]{32}$/i.test(run))throw Error('Invalid session');
  const file='decisions-'+run+'.jsonl',stats={decisions:0,schemas:{},episodes:0};
  const notes=new Map();
  if(existsSync(join(dir,file)))for await(const row of records(file,stats)){
    if(row.run!==run)throw Error('Mismatched decisions session');
    if(row.seq>limit)break;
    if(row.event!=='decision')continue;
    stats.decisions++;inc(stats.schemas,row.schema_version);
    if(row.episode){notes.set(row.seq,row);stats.episodes++}
  }
  return {stats,notes};
}
function experience(d,old,f){
  const level=f.Level-old.Level;
  const xp=f.Xp-old.Xp+(level===1?old.NextXp:0);
  if((level===0||level===1)&&xp>=0)d.xp=xp;
  else d.invalid=true;
}
function gains(old,f){
  const d={xp:0,work:[],credits:0};
  if(!old)return d;
  experience(d,old,f);

  const before=new Map((old.Work??[]).map(w=>[workKey(w),w.Current]));
  for(const w of f.Work??[]){
    const add=w.Current-before.get(workKey(w));
    if(add>0){d.work.push(w);d.credits+=add}
  }
  return d;
}
function progress(s,row,d){
  const {frame:f}=row,r=s.report;
  r.xp+=d.xp;r.credits+=d.credits;if(d.invalid)r.xpDiscontinuities++;
  if(credit(d))s.progress=f;
  maxTime(r.longestNoGain,s.progress,f);
  const gap=f.Time-(s.prev?.Time??f.Time);
  if(gap>1)r.gaps++;
  if(moved(f)||gap>1||credit(d))s.idle=f;
  maxTime(r.longestStill,s.idle,f);
}
const engaged=(f,enemies)=>f.Combat||enemies.length;
function engagement(s,f,enemies){
  if(!s.fight&&!engaged(f,enemies))return;
  const b=s.fight??={from:f.Seq,time:f.Time,ids:new Map(),minHP:f.Hp};
  b.minHP=Math.min(b.minHP,f.Hp);
  for(const u of enemies)b.ids.set(u.Id,u.Entry);
  if(interrupted(s,f))b.gap=true;
  for(const u of f.Units)if(death(b,u))b.kill=f.Seq;
  if(engaged(f,enemies))return;
  finishFight(s,f,b);
}
function finishFight(s,f,b){
  const type=b.gap?'interrupted':b.ids.size===1?'solo':b.ids.size>1?'multiple':'unidentified';
  inc(s.report.fights,type);
  if(type==='solo'&&b.kill){
    inc(s.report.fights,'soloKills');
    bump(s.report.soloExamples,{from:b.from,to:f.Seq,entry:[...b.ids.values()][0],death:b.kill,minHP:b.minHP});
  }
  s.fight=null;
}
function windowTick(s,f,enemies,d){
  const quests=(f.Journal??[]).filter(q=>q.Phase==='Active').map(q=>q.Id).sort().join(',');
  const area=[f.Map,f.Zone,f.Level,quests].join('/');
  if(!s.window||s.window.area!==area||!close(f,s.prev)){
    s.window={area,from:f.Seq,time:f.Time,xp:0,credits:0,composition:new Map(),max:0};
    return;
  }
  const w=s.window;
  w.xp+=d.xp;w.credits+=d.credits;w.max=Math.max(w.max,enemies.length);
  for(const u of enemies)w.composition.set(u.Id,u.Entry+':'+u.Level);
  if(f.Time-w.time<60)return;
  const group=[area,w.max,[...w.composition.values()].sort().join(',')].join('/');
  if(w.max>0)s.windows.push({group,from:w.from,to:f.Seq,xp:w.xp,credits:w.credits,seconds:round(f.Time-w.time)});
  s.window=null;
}
function seeBodies(s,f){
  for(const u of f.Units){
    const k=key(f,u.Id);
    if(!u.Dead){s.bodies.delete(k);continue}
    if(!own(u))continue;
    if(!s.bodies.has(k)){
      const b={life:s.history.length+1,entry:u.Entry,from:f.Seq,attempts:0};
      s.bodies.set(k,b);s.history.push(b);
    }
    const b=s.bodies.get(k);b.last=f.Seq;
    b.far=Math.hypot(f.Pos.X-u.Pos.X,f.Pos.Y-u.Pos.Y)>40;
  }
}
function bagChanged(before,f){
  return increase(before.BagUnits,f.BagUnits)||increase(before.Bag?.Water,f.Bag?.Water)||f.Slots>=0&&f.Slots<before.Slots;
}
function gainProof(before,f,b){
  if(f.Camp?.Coins>before.Camp?.Coins)return 'coins';
  if(bagChanged(before,f))return 'bag';
  if(gains(before,f).work.some(w=>w.Item>0&&w.Creatures.includes(b.entry)))return 'item-credit';
}
function invalidLoot(s,f,u,before){
  return f.Time-before.Time>3||interrupted(s,f)||f.Dead||u&&!u.Dead;
}
function readResult(s,f){
  if(!s.pending)return;
  const {b,id,before}=s.pending,u=observed(f,id);
  if(invalidLoot(s,f,u,before)){s.pending=null;return}
  if(f.Ui.Pane==='Loot'&&f.Ui.LootId!==id){s.pending=null;return}
  const proof=gainProof(before,f,b);
  if(!proof)return;
  if(own(u)||f.Ui.Pane==='Loot'){b.partial=f.Seq;return}
  b.gain=f.Seq;b.proof=proof;s.pending=null;
}
function attempt(s,{frame:f,answer,effect}){
  const a=answer?.Action;
  if(!a||!['interact','loot'].includes(effect))return;
  const b=s.bodies.get(key(f,a.Id));
  if(!b||!own(observed(f,a.Id)))return;
  b.attempts++;b.attempt??=f.Seq;
  if(s.pending&&s.pending.id!==a.Id)s.ambiguous=f.Time+3;
  s.pending=f.Time<s.ambiguous?null:{id:a.Id,b,before:f};
}
function transition(s,f,text,parent){
  const [kind,body,state]=text.split(' '),e=s.report.episodes;
  inc(e.transitions,kind);
  if(kind==='loot'){
    const b=s.bodies.get(key(f,body.split('/')[2]));
    if(b){
      b.state=state;
      if(['corridor','deferred','recover','bags','verify-right'].includes(state))b.defer={state,seq:f.Seq};
    }
  }
  const begin=text.match(/^begin (\d+) (\d+) quest=(\d+) (clear|local)/);
  if(begin)s.intent.set(key(f,begin[2]),{parent,from:f.Seq,quest:+begin[3],type:begin[4]});
}
function notes(s,{answer,frame:f,effect}){
  const a=answer?.Action,e=s.report.episodes;
  if(!a)return;
  if(Object.hasOwn(a,'Episode'))e.withField++;
  const note=episodeText(s,answer,effect);
  if(!note)return;
  e.rows++;bump(e.examples,f.Seq);
  const parent=+note.split('/')[1];
  for(const t of note.replace(/^\d+\/\d+\/\d+ /,'').split(' | '))transition(s,f,t,parent);
}
function episodeText(s,answer,effect){
  const a=answer.Action,e=s.report.episodes,r=s.index.notes.get(answer.Seq);
  const valid=r?.action===a.Op&&r.adapter===effect;
  if(r&&(!valid||a.Episode&&r.episode!==a.Episode))e.mismatch++;
  return a.Episode||(valid?r.episode:null);
}
function diversion(a,parent,job){
  return a.Quest>0&&a.Quest!==parent&&job?.type==='local'&&job.parent===parent&&job.quest===a.Quest;
}
function startCase(s,row){
  const {answer,frame:f}=row,a=answer.Action,k=key(f,a.Id);
  const parent=answer.Agenda?.Quest,job=s.intent.get(k);
  if(!parent||f.Combat||s.tracked.has(k))return;
  const clear=a.LootGuard&&a.LootGuard!=='0';
  const passing=diversion(a,parent,job);
  if(!clear&&!passing)return;
  track(s,f,k,a,parent,clear);
}
function track(s,f,k,a,parent,clear){
  const target=clear?s.bodies.get(key(f,a.LootGuard)):null;
  const c={type:clear?'clear':'passing',from:f.Seq,parent,quest:a.Quest,guarded:target?.life};
  s.tracked.set(k,{c,target,start:f.Time});
  s.report.cases.push(c);
}
function resumed(answer,c){
  return c.pickup&&answer.Agenda?.Quest===c.parent&&answer.Action.Quest===c.parent;
}
function checkpoint(s,{c,target},k){
  const b=c.type==='clear'?target:s.bodies.get(k);
  if(!b)return;
  if(b.defer?.seq>c.death)c.barrier=b.defer;
  if(b.gain>c.death)c.pickup=b.gain;
}
const successfulCast=row=>row.effect==='cast'&&row.answer?.Action.Op==='Cast';
const outOfScope=(s,f,tracked)=>f.Time-tracked.start>120||interrupted(s,f);
function followCases(s,row){
  const {frame:f,answer}=row;
  const cast=successfulCast(row);
  for(const [k,tracked] of s.tracked){
    if(outOfScope(s,f,tracked)){s.tracked.delete(k);continue}
    const u=f.Units.find(x=>key(f,x.Id)===k);
    if(u?.Dead)tracked.c.death??=f.Seq;
    if(!tracked.c.death)continue;
    checkpoint(s,tracked,k);
    const c=tracked.c;
    if(cast&&resumed(answer,c)){c.resume=f.Seq;s.tracked.delete(k)}
  }
  if(cast)startCase(s,row);
}
function commands(s,row){
  const {effect,frame:f,answer}=row,r=s.report;
  countHalts(s,f,effect);
  if(effect==='stale')r.stale++;
  if(row.ageMs>250)r.ageAbove250++;
  if(overage(f,answer))r.lateReplies++;
  if(['Claim','Gather','Sell','Cook','Equip','StockWater','BuyBag','Reel','MakeRoom','Learn','StockReagent','BuyRecipe','MergeWater','MakeBandage'].includes(answer?.Action.Op))s.pending=null;
}
function countHalts(s,f,effect){
  const r=s.report;
  if(effect==='halt'){
    r.halt++;
    if(s.effect==='halt'&&s.prev?.Seq===f.Seq-1)r.repeatHalt++;
  }
  s.effect=effect;
}
function sample(s,row){
  const {frame:f}=row,r=s.report;
  s.progress??=f;s.idle??=f;r.from??=range(f);r.to=range(f);r.rows++;
  const d=gains(s.prev,f),enemies=f.Units.filter(u=>u.Attacker&&!u.Dead);
  if(f.Hp<r.minHP){r.minHP=f.Hp;r.minHPAt=f.Seq}
  r.maxAttackers=Math.max(r.maxAttackers,enemies.length);
  if(f.Dead)r.firstDead??=f.Seq;
  if(enemies.length>1)r.firstMultiple??=f.Seq;
  progress(s,row,d);engagement(s,f,enemies);windowTick(s,f,enemies,d);
  seeBodies(s,f);readResult(s,f);notes(s,row);commands(s,row);attempt(s,row);followCases(s,row);
  s.prev=f;
}
function result(b){
  return b.gain?'gains':b.state==='loot_empty'?'empty':b.partial?'partial':b.attempts?'unknown':'untouched';
}
function summarizeBodies(s){
  const r={lives:s.history.length,attempts:0,gains:0,partial:0,unknown:0,untouched:0,empty:0,departuresToReview:0,unresolved:[]};
  for(const b of s.history){
    r.attempts+=b.attempts;
    const state=result(b);
    r[state]++;
    if(state==='gains'||state==='empty')continue;
    if(b.far&&!b.defer&&!b.attempts&&s.report.to.seq>b.last+10)r.departuresToReview++;
    bump(r.unresolved,b);
  }
  return r;
}
function monitor(file){
  return {report:{file,rows:0,xp:0,credits:0,xpDiscontinuities:0,minHP:100,maxAttackers:0,gaps:0,
    longestStill:{seconds:0},longestNoGain:{seconds:0},halt:0,repeatHalt:0,stale:0,ageAbove250:0,lateReplies:0,
    fights:{solo:0,soloKills:0,multiple:0},soloExamples:[],episodes:{withField:0,rows:0,transitions:{},examples:[],mismatch:0},cases:[]},
    windows:[],history:[],bodies:new Map(),intent:new Map(),tracked:new Map()};
}
function status(row){
  return {seq:row.frame.Seq,utc:row.utc,mode:row.mode,parked:row.parked,hostPid:row.hostPid,pid:row.pid,
    playerPid:row.playerPid,bridgeBuild:row.bridgeBuild,playerBuild:row.answer?.PlayerBuild,
    hp:row.frame.Hp,combat:row.frame.Combat,attackers:row.frame.Units.filter(u=>u.Attacker&&!u.Dead).length};
}
async function openSession(file,run,limit){
  const s=monitor(file);
  s.run=run;s.index=await decisionIndex(run,limit);
  s.report.session=run.slice(0,8);s.report.decisions=s.index.stats;
  return s;
}
function finish(s,meta){
  const r=s.report;
  Object.assign(r,meta);
  if(!r.rows)return s;
  const marker=join(dir,r.file+'.ended');
  r.endMarkerMatches=existsSync(marker)&&readFileSync(marker,'utf8').trim()===s.run;
  r.seconds=round(r.to.time-r.from.time);r.loot=summarizeBodies(s);r.fights.open=!!s.fight;
  r.tenConfirmedSolo=r.fights.soloKills>=10;
  return s;
}
async function analyze(file,limit){
  const meta={sessions:0};
  let s=monitor(file);
  for await(const row of records(file,meta)){
    if(row.frame.Seq>limit)break;
    if(row.mode!=='f31')continue;
    if(row.session!==s.run){s=await openSession(file,row.session,limit);meta.sessions++}
    if(row.frame.Seq<=s.report.latest?.seq){
      if(row.effect==='dead-last-known'){s.report.terminal=row.effect;continue}
      throw Error('Sequence discontinuity in f31');
    }
    s.report.latest=status(row);
    sample(s,row);
  }
  return finish(s,meta);
}
async function latestSession(){
  for(const file of files){
    const s=await analyze(file,limit);
    if(s.run)return s;
  }
  return monitor(files[0]);
}
function compare(al,s){
  const pool=[...al.windows],matches=[];
  for(const w of s.windows){
    const i=pool.findIndex(b=>b.group===w.group);
    if(i>=0)matches.push({al:pool.splice(i,1)[0],current:w});
  }
  return {alWindows:al.windows.length,currentWindows:s.windows.length,count:matches.length,matches};
}
const current=await latestSession();
if(current.run&&current.report.file!==AL&&existsSync(join(dir,AL))){
  const baseline=await analyze(AL,endAL);
  current.report.comparable60s=compare(baseline,current);
}
function currentStatus(){
  const path=join(dir,'current.json');
  if(!existsSync(path))return;
  const row=parse(readFileSync(path,'utf8').replace(/^\uFEFF/,''));
  const sameSession=row.session===current.run&&row.log===current.report.file;
  return {...status(row),sameSession,ageSec:round((Date.now()-Date.parse(row.utc))/1000)};
}
if(!args.through)current.report.live=currentStatus();
const latest=current.report.latest;
if(latest)latest.ageAtReportSec=round((Date.now()-Date.parse(latest.utc))/1000);
console.log(JSON.stringify(current.report,null,2));

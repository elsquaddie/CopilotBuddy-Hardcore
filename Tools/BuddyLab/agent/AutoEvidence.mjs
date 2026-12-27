// node agent/AutoEvidence.mjs [datasets/agent]. Read-only, stdout is de-identified.
import {createReadStream, readFileSync} from 'node:fs';
import {createInterface} from 'node:readline';
import {join} from 'node:path';
import assert from 'node:assert/strict';
const fixtures=JSON.parse(readFileSync(new URL('./DecisionTests/fixtures/auto-archive.json',import.meta.url)));
const dir=process.argv[2]??join(process.env.BUDDYLAB_ROOT??'.','datasets','agent');
const round=n=>Math.round(n*100)/100;
const flat=(a,b)=>Math.hypot(a.X-b.X,a.Y-b.Y);
const distance=(a,b)=>Math.hypot(flat(a,b),a.Z-b.Z);
const bump=(map,k)=>map[k]=(map[k]??0)+1;
const workKey=w=>[w.Quest,w.Item,...(w.Item?[]:[...w.Creatures,...w.Objects])].join('/');
// Record transitions on a named witness without writing actor GUIDs to disk.
function follow(episode,f,a,effect,delta) {
  const {events,actor,body}=episode;
  const target=f.Units.find(u=>u.Id===actor);
  const corpse=f.Units.find(u=>u.Id===body&&u.OwnLoot);
  const d=u=>round(distance(f.Pos,u.Pos));
  const at=()=>({seq:f.Seq,hp:f.Hp,mana:f.Mana,xp:f.Xp,
    actor:target&&[target.Entry,d(target),target.Hp,target.Sight,target.Free],
    body:corpse&&d(corpse),separation:target&&corpse&&round(distance(target.Pos,corpse.Pos))});
  logEvents(events,at,{start:true,contact:target?.Attacker,dead:target?.Dead,xpGain:delta.xp>0,
    escape:a?.Op==='Escape',noMana:f.Mana===0,manaReady:f.Mana>=85});
  logTarget(events,at,target,corpse,f,a,effect);
}
function logEvents(events,at,checks) {
  for(const [name,started] of Object.entries(checks))
    if(started&&!events[name])events[name]=at();
}
function logTarget(events,at,target,corpse,f,a,effect){
  logEvents(events,at,{
    resumed:a?.Quest===748&&effect==='walk',reset:events.contact && target?.Hp===100 && !target.Attacker,
    lost:!target,notVisible:target&&!target.Sight,out:corpse&&distance(f.Pos,corpse.Pos)>=40,
    search:a?.Reason==='поиск в следующей группе'});
}
async function* rows(name){
  // Quote numeric GUIDs BEFORE parsing. Distinct units often have identical double values.
  for await(const line of createInterface({input:createReadStream(join(dir,name+'.jsonl'))})){
    if(!line.endsWith('}'))throw Error('Incomplete row in '+name.slice(0,6));
    yield JSON.parse(line.replace(/"(Id|LootId|Target)":(\d+)/g,'"$1":"$2"'));
  }
}
async function decisions(session,limit) {
  assert.match(session,/^[a-fA-F0-9]{32}$/);
  const commands=new Map();
  for await(const r of rows('decisions-'+session)){
    assert.equal(r.run,session);
    if(r.seq==null||r.seq>limit)continue;
    const id=r.command_id;
    if(!commands.has(id))commands.set(id,{effects:[]});
    const cmd=commands.get(id);
    if(r.event==='effect')cmd.effects.push([r.seq,r.result,r.evidence]);
    if(r.event!=='decision')continue;
    assert.equal(String(r.seq),id);
    assert.equal(r.decision_id,id);
    assert.equal(cmd.action,undefined);
    Object.assign(cmd,{action:r.action,target:r.target_id,adapter:r.adapter,sent:r.sent,accepted:r.accepted});
  }
  return commands;
}

function gameDelta(prev,f){
  if(!prev)return {xp:0,work:[]};
  const xp=f.Level===prev.Level?f.Xp-prev.Xp: f.Level===prev.Level+1?prev.NextXp-prev.Xp+f.Xp:NaN;
  assert.ok(Number.isFinite(xp)&&xp>=0);
  const old=new Map((prev.Work??[]).map(w=>[workKey(w),w.Current]));
  const work=(f.Work??[]).filter(w=>w.Current>old.get(workKey(w))).map(w=>[w.Quest,w.Current-old.get(workKey(w))]);
  return {xp,work};
}

function observeBodies(state,f){
  for(const u of f.Units){
    const key=f.Map+'/'+u.Id;
    const previous=state.current.get(key);
    if(!u.Dead){
      if(previous&&!previous.aliveAgain) previous.aliveAgain=f.Seq;
      continue;
    }
    if(!u.OwnLoot)continue;
    let life=previous;
    if(!life||life.aliveAgain){
      life={serial:state.all.length+1,entry:u.Entry,first:f.Seq,attempts:[],proof:[]};
      state.current.set(key,life);
      state.all.push(life);
    }
    life.last=f.Seq;
  }
}

const ownedBody=(u,id)=>u.Id===id && u.Dead && u.OwnLoot;
function recordGain(state,f,prev,delta){
  const {life,id,quests}=state.pending;
  if(f.Ui.Pane==='Loot'&&f.Ui.LootId===id)life.window=f.Seq;
  const evidence=delta.work.filter(([q])=>quests.includes(q));
  const coins=f.Camp?.Coins-prev.Camp?.Coins;
  if(!evidence.length && !(coins>0))return;
  const owned=f.Units.some(u=>ownedBody(u,id));
  life.proof.push({seq:f.Seq,work:evidence,coins:coins>0?coins:0,stillOwn:owned});
  if(!owned)state.pending=null;
}

function readLoot(state,f,prev,delta){
  const active=state.pending;
  if(active && (f.Time-active.at>2 || f.Map!==prev.Map)) state.pending=null;
  if(state.pending)recordGain(state,f,prev,delta);
}
function attribute(state,f,prev,a,cmd,delta){
  readLoot(state,f,prev,delta);
  if(!cmd?.sent||!cmd.accepted)return;
  if(a.Op==='Interact'&&cmd.adapter==='interact') startLoot(state,f,a);
  else if(!['Wait','Halt','Walk','TakeLoot'].includes(a.Op))state.pending=null;
}
function startLoot(state,f,a){
  const body=f.Units.find(u=>ownedBody(u,a.Id));
  state.pending=null;
  if(!body)return;
  const life=state.current.get(f.Map+'/'+a.Id);
  const quests=(f.Work??[]).filter(w=>w.Item>0 && w.Creatures.includes(body.Entry)).map(w=>w.Quest);
  life.attempts.push(f.Seq);
  state.pending={life,id:a.Id,at:f.Time,quests};
}
function unitSample(u,f){
  const status=u.Rooted?'root':u.Dead?'own':u.Sight?'visible':'hidden';
  return [u.Entry,round(distance(u.Pos,f.Pos)),round(flat(u.Pos,f.Pos)),status];
}
function trace(row,cmd,delta){
  const {frame:f,answer:ans,effect}=row, a=ans.Action;
  return {seq:f.Seq,answer:ans.Seq,op:a.Op,reason:a.Reason,effect,sent:cmd.sent,accepted:cmd.accepted,
    ledger:cmd.effects,primary:ans.Agenda?.Quest,quest:a.Quest,neighbors:a.Forecast?.Neighbors,
    exit:a.Forecast?.Exit?.length??null,hp:f.Hp,mana:f.Mana,slots:f.Slots,delta,
    work748:f.Work?.filter(w=>w.Quest===748).map(w=>w.Current),
    units:f.Units.filter(u=>u.Attacker||u.OwnLoot||u.Id===a.Id).map(u=>unitSample(u,f))};
}
function checkWindows(tag,points,all,fixture) {
  for(const [seq,[op,effect,entry]] of Object.entries(fixture.points)){
    const t=points[seq];
    assert.equal(t.op,op,seq);
    assert.equal(t.effect,effect,seq);
    if(entry)assert.equal(t.target,entry,seq);
  }
  if(tag==='124132'){
    assert.equal(points[22151].neighbors,0);
    assert.equal(points[22303].attackers,2);
    assert.ok(points[22383].units.some(u=>u[3]==='root'&&Math.abs(u[2]-4)<.2));
    return;
  }
  for(const [start,end,expected] of fixture.bodies){
    const body=all.find(l=>l.first===start && l.entry===2956);
    assert.ok(body,'life '+start);
    assert.equal(body.attempts.filter(n=>n<=end).length,expected,'attempts '+start);
  }
  assert.deepEqual(Array.from({length:9},(_,i)=>points[12146+i].effect),fixture.opening);
  assert.equal(points[12154].exit,3);
  assert.equal(points[12155].exit,null);
  assert.equal(points[3783].primary,748);
  assert.equal(points[3783].quest,761);
  assert.deepEqual(points[3374].work748,[3,0]);
  assert.deepEqual(points[3464].work748,[3,1]);
}

async function* observations(tag,limit,gaps,modes){
  let lastMode,lastSeq,session,commands;
  for await(const row of rows('field-20261221-'+tag)){
    const {frame:f,mode}=row;
    if(f.Seq>limit)break;
    if(!session){session=row.session;commands=await decisions(session,limit);}
    assert.equal(session,row.session);
    if(lastSeq!=null){
      assert.ok(f.Seq>lastSeq);
      if(f.Seq!==lastSeq+1)bump(gaps,f.Seq-lastSeq-1);
    }
    lastSeq=f.Seq;
    if(mode!==lastMode){modes.push([f.Seq,mode]);lastMode=mode;}
    if(mode!=='f31')continue;
    yield {row,cmd:match(row,commands)};
  }
  assert.equal(lastSeq,limit);
}
function match(row,commands){
  if(!row.answer)return null;
  const {answer:ans,frame:f,effect}=row, a=ans.Action;
  const cmd=commands.get(String(ans.Seq));
  assert.ok(cmd?.action,'unmatched '+f.Seq);
  assert.equal(cmd.action,a.Op);
  assert.equal(cmd.adapter,effect);
  const self=['Heal','Stomp'].includes(a.Op);
  assert.equal(cmd.target,self?row.heroId:a.Id==='0'?null:a.Id,`target mismatch at ${f.Seq}`);
  return cmd;
}

const inKitE=(tag,n)=>tag==='124132'&&n>=22180&&n<=22858;
function dispatch(stats,row,cmd,prev){
  const {frame:f,effect,answer:ans}=row;
  bump(stats.effects,effect);
  if(effect==='halt'&&stats.lastEffect==='halt'&&prev.Seq===f.Seq-1)stats.haltRepeat++;
  stats.lastEffect=effect;
  if(!cmd)return;
  bump(stats.age,f.Seq-ans.Seq);
  stats.compute.push(ans.ComputeMs);
  if(inKitE(stats.tag,f.Seq))
    for(const [n,,e] of cmd.effects)if(e==='halted')bump(stats.halted,n);
}

function timeBucket(prev,f){
  if(f.Seq!==prev.Seq+1||f.Time-prev.Time>.25)return 'gaps';
  if(prev.Combat)return 'combat';
  if(prev.Moving)return 'moving';
  return prev.Bag?.Eating||prev.Bag?.Drinking?'consuming':'other';
}
function progress(stats,f,prev,delta){
  stats.lastProgress??=f.Time;
  if(delta.xp||delta.work.length){
    stats.stall+=Math.max(0,f.Time-stats.lastProgress-30);
    stats.lastProgress=f.Time;
  }
  stats.xp+=delta.xp;
  stats.credits+=delta.work.reduce((n,[,count])=>n+count,0);
  if(prev){
    const key=timeBucket(prev,f);
    stats.times[key]=(stats.times[key]??0)+f.Time-prev.Time;
  }
}
function vitals(stats,f,prev){
  stats.minHp=Math.min(stats.minHp,f.Hp);
  stats.deaths+=Number(f.Dead===true && prev?.Dead!==true);
}
function spellbook(stats,f){
  for(const skill of f.Vitals?.Skills??[])stats.skills.add(skill.Base);
}
function scenario(state,f,a,effect,delta){
  const end=({3783:5300,5844:6100,13480:13900,17170:17697})[f.Seq];
  if(end){
    const body=f.Units.find(u=>u.Entry===2956 && u.OwnLoot);
    const blocker=body&&nearestThreat(f,body);
    const events=state.episodeResults[f.Seq]={};
    state.episode={end,actor:blocker?.Id??a.Id,body:body?.Id,events};
  }
  if(state.episode && f.Seq<=state.episode.end)follow(state.episode,f,a,effect,delta);
}
function nearestThreat(f,body){
  return f.Units.filter(u=>u.Hostile&&!u.Dead)
    .sort((x,y)=>distance(x.Pos,body.Pos)-distance(y.Pos,body.Pos))[0];
}
function recordPoint(state,row,cmd,delta,attackers){
  const {frame:f}=row;
  const t=trace(row,cmd,delta);
  t.target=f.Units.find(u=>u.Id===row.answer.Action.Id)?.Entry;
  t.attackers=attackers;
  state.prevMark=state.points[f.Seq]=t;
  if(f.Seq===12124) t.candidates=f.Units.filter(u=>[2956,2969].includes(u.Entry)&&u.Free&&distance(u.Pos,f.Pos)<56)
    .map(u=>[u.Entry,round(distance(u.Pos,f.Pos)),u.Sight,f.Work.filter(w=>w.Creatures.includes(u.Entry)).map(w=>w.Quest)]);
  checkLife(state,f);
}
function checkLife(state,f){
  if(f.Seq===7234)state.repeatGuid=f.Units.find(u=>u.Entry===2958&&u.OwnLoot).Id;
  if(f.Seq===17836){
    assert.ok(f.Units.some(u=>u.Id===state.repeatGuid&&u.OwnLoot));
    state.respawn=state.all.find(l=>l.first===7234)?.aliveAgain;
    assert.ok(state.respawn>7234&&state.respawn<17836);
  }
}

function checkEpisodes(episodeResults){
  assert.equal(episodeResults[3783].contact.seq,3876);
  assert.ok(!episodeResults[3783].xpGain && episodeResults[3783].reset);
  assert.ok(episodeResults[17170].out.seq<episodeResults[17170].manaReady.seq);
}
async function audit(tag,fixture){
  const {limit}=fixture, points={}, compute=[], modes=[],gaps={}, effects={}, age={}, halted={}, times={};
  const marks=new Set(tag==='140231'?[2823,2986,3369,3374,3459,3464,3769,3783,5690,5844,6429,7234,10920,11180,12124,
    ...Array.from({length:15},(_,i)=>12144+i),13106,13480,14311,16506,16723,17170,17300,17457,17697,17836]:[22151,22303,22383,22861]);
  const state={current:new Map(),all:[],episodeResults:{},points};
  const stats={tag,compute,effects,age,halted,times,skills:new Set(),xp:0,credits:0,minHp:100,
    peak:0,deaths:0,stall:0,haltRepeat:0};
  let first,prev,frames=0;
  for await(const {row,cmd} of observations(tag,limit,gaps,modes)){
    const {frame:f,answer:ans,effect}=row, a=ans?.Action;
    first??=f;
    frames++;
    if(state.prevMark){state.prevMark.next=[f.Seq,f.Hp,f.Mana,f.Combat,f.Ui.Pane];state.prevMark=null;}
    dispatch(stats,row,cmd,prev);
    const delta=gameDelta(prev,f);
    if(tag==='140231')scenario(state,f,a,effect,delta);
    progress(stats,f,prev,delta);
    vitals(stats,f,prev);
    spellbook(stats,f);
    const attackers=f.Units.filter(u=>u.Attacker&&!u.Dead).length;
    stats.peak=Math.max(stats.peak,attackers);
    observeBodies(state,f);
    attribute(state,f,prev,a,cmd,delta);
    if(marks.has(f.Seq))recordPoint(state,row,cmd,delta,attackers);
    prev=f;
  }
  const {skills,xp,credits,minHp,peak,deaths,stall,haltRepeat,lastProgress}=stats;
  const {episodeResults,respawn}=state, joined=compute.length, missing=frames-joined;
  assert.equal(frames,fixture.frames);
  assert.equal(skills.has(339),fixture.rootsSeen);
  checkWindows(tag,points,state.all,fixture);
  compute.sort((a,b)=>a-b);
  const percentile=p=>round(compute[Math.ceil(compute.length*p)-1]);
  const seconds=round(prev.Time-first.Time);
  const noGainAfter30=round(stall+Math.max(0,prev.Time-lastProgress-30));
  if(tag==='140231')checkEpisodes(episodeResults);
  return {tag,frames,modes,first:first.Seq,limit,seconds,gaps,joined,missing,lag:age,levels:[first.Level,prev.Level],
    skills:[...skills],xp,credits,minHp,peak,deaths,times:Object.fromEntries(Object.entries(times).map(([k,v])=>[k,round(v)])),
    noGainAfter30,p95:percentile(.95),p99:percentile(.99),effects,haltRepeat,halted,respawn,bodies:state.all,episodeResults,points};
}
const result=[];
for(const [tag,fixture] of Object.entries(fixtures))result.push(await audit(tag,fixture));
console.log(JSON.stringify(result,null,2));

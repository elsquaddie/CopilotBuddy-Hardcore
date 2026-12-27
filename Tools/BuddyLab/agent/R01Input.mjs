// Keep entity keys as decimal strings before JSON.parse can round UInt64s.
import {createReadStream,existsSync,statSync} from 'node:fs';
import {join} from 'node:path';
import {createInterface} from 'node:readline';

const ids=/"(Id|Guid|LootGuard|GuardedSource|LootId|Target|HitBy|target_id|direct_source_id|command_id|snapshot_id)"\s*:\s*(\d+)(?=\s*[,}])/g;
export const parse=line=>JSON.parse(line.replace(ids,'"$1":"$2"'));
export const inc=(obj,key,n=1)=>obj[key]=(obj[key]??0)+n;
export const round=x=>Math.round(x*100)/100;
export const sample=(array,value)=>{if(array.length<10)array.push(value)};
export const isField=name=>/^field-\d{8}-\d{6}\.jsonl$/.test(name);

// Pin the byte range even for a growing file. A truncated last nested object
// can itself end in "}". Never classify a malformed interior row as a tail.
export async function* records(path,stats){
  const size=statSync(path).size;
  if(!size)return;
  const input=createReadStream(path,{end:size-1,highWaterMark:256*1024});
  const lines=createInterface({input,crlfDelay:Infinity});
  let n=0,bad=false;
  try{
    for await(let line of lines){
      if(bad)throw Error('Invalid internal row at line '+n);
      if(++n===1)line=line.replace(/^\uFEFF/,'');
      let row;
      try{row=parse(line)}
      catch{bad=true;continue}
      yield row;
    }
    if(bad)stats.partialTail=true;
  }finally{lines.close();input.destroy()}
}

function chooseDecision(d){
  const {schema_version,seq,command_id,action,adapter,target_id,quest_id,rank_spell_id,
    episode,sent,accepted,result,ms,snapshot_ms,age_ms,bridge_mvid,player_mvid,
    primary_id,objective_revision,episode_id,life_id,guarded_life_id,lives,receipt_phase,evidence_quality,status,
    reason,hero_id,plan,attempt_id,receipt_id}=d;
  return {schema_version,seq,command_id,action,adapter,target_id,quest_id,rank_spell_id,
    episode,sent,accepted,result,ms,snapshot_ms,age_ms,bridge_mvid,player_mvid,
    primary_id,objective_revision,episode_id,life_id,guarded_life_id,lives,receipt_phase,evidence_quality,status,
    reason,hero_id,plan,attempt_id,receipt_id,effects:[]};
}
function decisionProblem(row){
  const {seq,command_id,snapshot_id,schema_version,result,receipt_phase}=row;
  if(!Number.isSafeInteger(seq)||String(seq)!==command_id)return 'command_id';
  if(snapshot_id!=null&&snapshot_id!==command_id)return 'snapshot_id';
  // A receipt cannot by itself be the subsequent readback.
  if(['confirmed','partial','opened','empty'].includes(result))return 'dispatch_result';
  if(schema_version!==3)return;
  if(receipt_phase!=null&&receipt_phase!==result)return 'dispatch_result';
  if(row.source==='bridge'&&snapshot_id!==command_id)return 'snapshot_id';
  const key=row.run+'/'+command_id;
  if(row.receipt_id!==key+'/receipt')return 'receipt_id';
  if(row.sent!=null&&(row.attempt_id??null)!==(row.sent?key+'/attempt':null))return 'attempt_id';
}
function decision(index,row){
  const {stats,notes}=index;
  stats.decisions++;inc(stats.schemas,row.schema_version);
  if(row.episode)stats.episodes++;
  if(notes.has(row.seq)){
    notes.get(row.seq).invalid='duplicate_command';
    stats.duplicates++;
    return;
  }
  const d=chooseDecision(row);
  d.invalid=decisionProblem(row);
  notes.set(row.seq,d);
}
function invalidOwner(d,e){
  if(e.schema_version!==d.schema_version)return true;
  if(e.schema_version===3&&(!e.hero_id||!e.bridge_mvid||!e.player_mvid||!e.effect_id))return true;
  if(e.hero_id!=null&&d.hero_id!==e.hero_id)return true;
  if(e.bridge_mvid!=null&&e.bridge_mvid!==d.bridge_mvid)return true;
  if(e.player_mvid!=null&&e.player_mvid!==d.player_mvid)return true;
  return e.effect_id!=null&&e.effect_id!==[e.run,e.command_id,'effect',e.revision].join('/');
}
function invalidRevision(d,e){
  const prior=d.effects.at(-1);
  if(e.schema_version===2)return !!prior;
  if(typeof e.final!=='boolean'||typeof e.late!=='boolean')return true;
  if(!Number.isInteger(e.revision)||e.revision!==d.effects.length+1)return true;
  return prior?.final===true||(e.previous??null)!==(prior?.result??null);
}
function invalidOrder(d,e){
  const prior=d.effects.at(-1);
  if(!Number.isFinite(d.ms)||!Number.isFinite(e.ms)||e.ms<(prior?.ms??d.ms))return true;
  if(e.seq===null)return e.snapshot_id!=null||e.evidence!=='ended_before_readback';
  if(!Number.isSafeInteger(e.seq)||e.seq<=(prior?.seq??d.seq)||e.ms<=d.ms)return true;
  return (e.snapshot_id!=null||e.source==='bridge')&&e.snapshot_id!==String(e.seq);
}
function effect(index,row){
  const {stats,notes}=index;
  const d=notes.get(Number(row.command_id));
  if(!d||d.command_id!==row.command_id){
    if(row.evidence==='worker_reply_missing')stats.missingReplies++;
    else stats.orphans++;
    return;
  }
  const {seq,result,evidence,ms,revision=1,previous,final=true,late=false}=row;
  if(invalidOwner(d,row)||invalidRevision(d,row)||invalidOrder(d,row)){
    d.invalid='effect_order';stats.invalidEffects++;
    return;
  }
  d.effects.push({seq,result,evidence,ms,revision,previous,final,late});
}
function indexEvent(index,row,run,limit){
  const {stats}=index;
  if(row.run!==run){stats.foreign++;return}
  if(![2,3].includes(row.schema_version)){stats.unsupported++;return}
  if(row.seq>limit){index.cut=true;return}
  switch(row.event){
    case 'decision':decision(index,row);break;
    case 'effect':if(!index.cut||row.seq!=null)effect(index,row);break;
    case 'reply_missing':stats.missingReplies++;break;
    case 'progress':index.progress.set(row.seq,row);break;
    case 'shutdown':if(!index.cut)index.end=row;break;
    default:stats.other++;
  }
}
export async function decisionIndex(dir,run,limit){
  if(!/^[a-f0-9]{32}$/i.test(run))throw Error('Invalid session');
  const file=join(dir,'decisions-'+run+'.jsonl');
  const stats={decisions:0,schemas:{},episodes:0,foreign:0,duplicates:0,unsupported:0,
    invalidEffects:0,missingReplies:0,orphans:0,other:0,available:existsSync(file)};
  const index={stats,notes:new Map(),progress:new Map()};
  if(stats.available)for await(const row of records(file,stats))indexEvent(index,row,run,limit);
  return index;
}

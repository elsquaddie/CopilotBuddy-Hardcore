// Raw frame transitions are independent of the historical decision verdict.
import {inc,round} from './R01Input.mjs';

export const competing=new Set(['Claim','Gather','Learn','StudySkill','TakeFlight','Sell','BuyBag','Cook','Equip','MakeRoom',
  'StockWater','StockReagent','BuyRecipe','MergeWater','MakeBandage','Reel']);
const changed=(old,f)=>Number.isFinite(old.HealthPoints)&&Number.isFinite(f.HealthPoints)
  ?f.HealthPoints-old.HealthPoints:f.Hp-old.Hp;
const itemCount=(f,k)=>f.ItemCounts?.[k]??0;
const pending=t=>{
  if(!['cancelled','superseded','rejected','stopped','partial','opened'].includes(t.state))t.state='unknown';
  delete t.observed;t.quality='unverified';
};
export function confirm(t,f,quality){
  t.state='confirmed';t.observed=f.Seq;t.quality=quality;
  const elapsed=f.Time*1000-t.atMs;
  if(elapsed>=0)t.effectMs=round(elapsed);
}

export function initEvidence(s){
  const r=s.report;
  r.stops={issued:0,confirmed:0,duplicateClaims:0,recorded:0,edges:[]};
  r.water={issued:0,confirmed:0,ambiguous:0,orders:[]};
  r.combatEvidence={frames:0,hpChanges:0,unexplained:0,unavailable:0,missingCounters:0,
    decreases:0,increases:0,withSignal:0,resets:0,lostSignals:null};
  r.work=[];s.stopping=[];
  r.progress={matched:0,mismatch:0,unpaired:0,events:[]};
}
function damageQuality(b,old,f,delta){
  b.hpChanges++;
  const down=delta<0;
  inc(b,down?'decreases':'increases');
  const key=down?'DamageEvents':'HealEvents';
  const before=old.CombatTotals?.[key],after=f.CombatTotals?.[key];
  if(!Number.isFinite(before)||!Number.isFinite(after))b.unavailable++;
  else if(after<before)b.resets++;
  else if(after===before)b.unexplained++;
  else b.withSignal++;
}
function combat(s,f){
  const b=s.report.combatEvidence,old=s.prev;
  if(Number.isFinite(f.LostSignals))b.lostSignals=Math.max(b.lostSignals??0,f.LostSignals);
  if(!f.Combat&&!old?.Combat)return;
  b.frames++;
  if(!f.CombatTotals)b.missingCounters++;
  if(!old||s.break)return;
  const delta=changed(old,f);
  if(delta)damageQuality(b,old,f,delta);
}

function haltEdge(s,f){
  if(s.break||f.Moving)s.still=null;
  if(s.still){s.still.stillFrames++;s.still.until=f.Seq}
  const pending=s.stopping.filter(x=>f.Time-x.time<=3);
  if(f.Moving){s.stopping=pending;return}
  s.stopping=[];
  if(!s.prev?.Moving||!pending.length)return;
  const stops=s.report.stops,owner=pending[0].t;
  confirm(owner,f,'moving_to_still');
  stops.confirmed++;
  const claims=pending.filter(x=>x.t.recorded==='confirmed').length;
  stops.duplicateClaims+=Math.max(0,claims-1);
  s.still={seq:f.Seq,command:owner.command,frame:owner.frame,orders:pending.length,until:f.Seq,stillFrames:1};
  stops.edges.push(s.still);
}
function halt(s,t,f){
  if(t?.op!=='Halt'||!t.accepted)return;
  const b=s.report.stops;
  t.moving=f.Moving;
  b.issued++;
  if(t.recorded==='confirmed')b.recorded++;
  pending(t);
  if(f.Moving)s.stopping.push({t,time:f.Time});
}

function stockable(f,a){
  const p=a.Pack;
  if(f.Camp?.Water&&!f.Camp.Water.some(o=>['Item','Quantity','Price','Slot'].every(k=>o[k]===p?.[k])))return false;
  return f.Ui?.Pane==='Merchant'&&p?.Item===a.Item&&p?.Quantity>0&&p?.Price>0&&
    f.Bag?.Water>=0&&f.Bag.Water+p.Quantity<=20&&f.Camp?.Coins>=p.Price;
}
function startWater(s,t,f,a){
  if(t?.op!=='StockWater'||!t.accepted)return;
  const {water}=s.report;
  water.issued++;
  const order={command:t.command,frame:f.Seq,delay:t.delay,quest:t.quest,item:a.Item,price:a.Pack?.Price,
    quantity:a.Pack?.Quantity,before:f.Bag?.Water,coins:f.Camp?.Coins,recorded:t.recorded};
  water.orders.push(order);pending(t);
  if(s.stock||f.Time<s.stockBlocked){
    water.ambiguous+=s.stock?2:1;
    s.stock=null;s.stockBlocked=f.Time+3;
  }else if(stockable(f,a))s.stock={before:f,t,order};
}
function checkWater(s,f){
  if(!s.stock)return;
  const {before,t,order}=s.stock;
  if(f.Time-before.Time>6||f.Level!==before.Level){s.stock=null;return}
  if(order.coins-f.Camp?.Coins!==order.price||f.Bag?.Water-order.before!==order.quantity)return;
  const detail=before.ItemCounts!=null||f.ItemCounts!=null;
  if(detail&&(!before.ItemCounts||!f.ItemCounts||itemCount(f,order.item)-itemCount(before,order.item)!==order.quantity))return;
  confirm(t,f,detail?'item':'aggregate');
  Object.assign(order,{observed:f.Seq,after:f.Bag.Water,remaining:f.Camp.Coins,quality:t.quality});
  s.report.water.confirmed++;s.stock=null;
}
function progressMatches(p,s,f,gains){
  if(p.Kind==='work')return gains.changes.some(w=>w.quest===p.Quest&&w.item===p.Item&&w.before===p.From&&w.after===p.To);
  if(p.Kind==='xp')return gains.xp===p.To-p.From&&p.From===s.prev?.Xp;
  if(p.Kind!=='journal')return false;
  const stage=b=>b?.Journal?.find(q=>Number(q.Id)===p.Quest)?.Phase;
  return [stage(s.prev),stage(f)].join('->')===p.Objective;
}
function progress(s,row,gains){
  const f=row.frame,record=s.index.progress.get(f.Seq);
  if(!record)return;
  s.index.progress.delete(f.Seq);
  const out=s.report.progress;
  const ok=(!record.bridge_mvid||record.bridge_mvid===row.bridgeBuild?.Module)&&
    (!record.player_mvid||!row.answer||record.player_mvid===row.answer.PlayerBuild?.Module);
  for(const p of record.progress){
    const matched=ok&&progressMatches(p,s,f,gains);
    inc(out,matched?'matched':'mismatch');
    out.events.push({seq:f.Seq,kind:p.Kind,quest:p.Quest,item:p.Item,before:p.From,after:p.To,quality:p.Quality,matched});
  }
}
export function readEvidence(s,row,t,gains){
  const {frame:f}=row;
  if(s.break||f.Dead||f.LinkRecovering){s.stopping=[];s.stock=null}
  combat(s,f);
  progress(s,row,gains);
  for(const credit of gains.changes)if(credit.delta>0)s.report.work.push({seq:f.Seq,...credit});
  haltEdge(s,f);checkWater(s,f);
  if(t?.accepted&&competing.has(t.op)&&t.op!=='StockWater')s.stock=null;
  halt(s,t,f);startWater(s,t,f,row.answer?.Action);
}
export function finishEvidence(s){
  const b=s.report.combatEvidence;
  s.report.progress.unpaired=s.index.progress.size;
  b.quality=b.unexplained||b.unavailable||b.resets||b.lostSignals?'low':b.withSignal?'observed':'unknown';
  b.unexplainedFraction=b.hpChanges?(b.unexplained+b.unavailable+b.resets)/b.hpChanges:null;
}

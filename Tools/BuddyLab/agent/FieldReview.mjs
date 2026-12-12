import { createReadStream, readFileSync } from "node:fs";
import { createInterface } from "node:readline";
import { fileURLToPath } from "node:url";
import path from "node:path";

const data = fileURLToPath(new URL("../datasets/agent/", import.meta.url));
const file = process.argv[2] || JSON.parse(readFileSync(path.join(data,"current.json"),"utf8")).log;
if(!/^field-\d{8}-\d{6}\.jsonl$/.test(file)) throw new Error("Use the name of a field session.");
const stream = createInterface({input:createReadStream(path.join(data,file)),crlfDelay:Infinity});
let run,previous,prevState;
const sessions = [];
const fixed = x=>Math.round(x*10)/10;
const distance = (p,q)=>Math.hypot(p.X-q.X,p.Y-q.Y,p.Z-q.Z);
const stat = samples=>{
    const values=samples.filter(Number.isFinite).sort((a,b)=>a-b);
    const q=x=>values.length?fixed(values[Math.floor((values.length-1)*x)]):null;
    return {n:values.length,median:q(.5),p95:q(.95),max:q(1)};
};
const state = f=>[f.Hunt,f.Delivery,f.Rite,f.Chief,f.Belts,f.Heads,f.Meat,f.Feathers].join("/");
for await (const line of stream) {
    let row;
    try {row=JSON.parse(line);} catch {continue;}
    const f=row.frame, answer=row.answer;
    if(row.mode==="observe") {
        if(run && f.Time-run.last<2) run.after=state(f);
        run=null;previous=null;
        continue;
    }
    if(!run || row.mode!==run.mode || f.Time-run.last>3) {
        run={mode:row.mode,start:f.Time,last:f.Time,origin:f.Pos,read:[],age:[],compute:[],latency:new Map(),
            effects:{},changes:[],path:0,minHp:100,minSlots:f.Slots,peakAttackers:0,spells:new Set(),frames:0,
            shots:0,plans:0,frameAge:[],maxDry:0,drySince:null};
        sessions.push(run);previous=null;prevState=null;
    }
    run.last=f.Time;
    run.end=f.Pos;
    run.minHp=Math.min(run.minHp,f.Hp);
    run.minSlots=Math.min(run.minSlots,f.Slots);
    run.peakAttackers=Math.max(run.peakAttackers,f.Units.filter(a=>a.Attacker).length);
    if(previous) run.path+=distance(f.Pos,previous.Pos);
    if(prevState!==state(f)){
        run.changes.push([fixed(f.Time-run.start),state(f)]);
        prevState=state(f);
    }
    run.effects[row.effect]=(run.effects[row.effect]||0)+1;
    if(answer) {
        run.frames++;
        run.age.push(row.ageMs);
        run.read.push(row.readMs);
        run.compute.push(answer.ComputeMs);
        if(answer.View) {
            run.shots=answer.View.Frames;
            run.frameAge.push(answer.View.AgeMs);
        }
        run.plans=answer.Plans??0;
        if(row.effect==="cast" || row.effect==="heal") run.spells.add(answer.Action.Spell);
        if(answer.Action.Op==="Stop" || answer.Action.Op==="Done") run.exit=answer.Action.Reason;
        if(answer.Action.Op==="Walk" && !f.Moving && row.mode!=="preview") {
            run.drySince??=f.Time;
            run.maxDry=Math.max(run.maxDry,f.Time-run.drySince);
        } else run.drySince=null;
    }
    if(f.Motion && f.Motion.FirstMoveMs!=null) run.latency.set(f.Motion.Start,f.Motion.FirstMoveMs);
    previous=f;
}
console.log(JSON.stringify({file,sessions:sessions.map(r=>{
    const dt=Math.max(.001,r.last-r.start);
    return {mode:r.mode,start:fixed(r.start),seconds:fixed(dt),travelYards:fixed(r.path),
        offset:fixed(distance(r.origin,r.end)),decisionsHz:fixed(r.frames/dt),visionFps:fixed(r.shots/dt),
        strategyHz:fixed(r.plans/dt),readMs:stat(r.read),decisionMs:stat(r.compute),
        beforeExecutionMs:stat(r.age),firstMovementMs:stat([...r.latency.values()]),frameAgeMs:stat(r.frameAge),
        maxWalkWithoutMotion:fixed(r.maxDry),effects:r.effects,spells:[...r.spells],
        peakAttackers:r.peakAttackers,minHp:r.minHp,minSlots:r.minSlots,changes:r.changes,after:r.after,exit:r.exit};
})},null,2));

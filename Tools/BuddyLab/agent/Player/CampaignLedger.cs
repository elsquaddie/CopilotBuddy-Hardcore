using System.Text.Json;

// A second accumulator follows only accepted world events. The same rules
// are applied to the file after closing the character, including its death.
internal sealed class CampaignLedger(string owner,CampaignExperience start)
{
    private readonly CampaignExperience replay=new(start.Level,start.Current);
    private readonly HashSet<long> victims=[];
    private readonly HashSet<int> paid=[];
    private long last=-1;
    private bool closed;
    public int Kills=>victims.Count;
    public void End()=>closed=true;

    public void Credit(string who,long tick,long id,int level,int quest,int gain,CampaignExperience xp)
    {
        if(closed || who!=owner || tick<last || tick<=0 || gain<0 || xp.Total!=replay.Total+gain)
            throw new InvalidDataException("Broken identity, time or XP continuity");
        if(quest==0)
        {
            if(id<=0 || level<=0 || victims.Contains(id) || CampaignExperience.KillXp(replay.Level,level)!=gain)
                throw new InvalidDataException("Unknown or repeated kill");
            victims.Add(id);
            replay.Kill(level);
        }
        else if(id!=0 || level!=0 || !CampaignExperience.CanReward(quest) || !paid.Add(quest) || replay.Reward(quest)!=gain)
            throw new InvalidDataException("Unverified quest payment");
        last=tick;
        if(replay.Level!=xp.Level || replay.Current!=xp.Current) throw new InvalidDataException("Level mismatch");
    }
}

internal sealed record CampaignEvent(string Hero,long Tick,string Event,int Level,int Total,int Hp,Point Pos,
    string Area,int Zone,long Source=0,int Entry=0,int MobLevel=0,int Quest=0,int Gain=0,int Coins=0,string Detail="");

// A planner decision to resume is only a candidate. Count a return once
// the observed journal advances that very counter on a later frame.
internal sealed class CampaignReturn
{
    private QuestStep? paused,pending;
    public int Confirmed {get;private set;}

    public void Observe(Snapshot s,IntentDecision? decision,CampaignWorld world)
    {
        if(pending is { } previous)
        {
            var now=IntentJournal.Read(s,previous.Quest,previous.Key);
            if(now!=null && (now.Phase==Stage.Ready && previous.Phase==Stage.Active ||
                now.Key==previous.Key && now.Current>previous.Current))
            {
                world.Note(s,"progress",previous.Quest,previous.Key,now.Phase==Stage.Ready?previous.Need:now.Current);
                Confirmed++;
                pending=null;
            }
        }
        if(decision is not {Quest:>0,Step:{Phase:Stage.Active} step}) return;
        if(decision.Choice.Kind is IntentKind.Defend or IntentKind.Loot or IntentKind.Recover &&
            paused==null && pending==null)
        {
            paused=step;
            world.Note(s,"interrupt",step.Quest,step.Key,step.Current);
        }
        if(decision is {Reason:"resumed",Choice.Kind:IntentKind.Quest} && paused!=null)
        {
            if(step.Quest==paused.Quest && step.Key==paused.Key && step.Need==paused.Need && step.Current>=paused.Current)
            {
                pending=step;
                world.Note(s,"resume",step.Quest,step.Key,step.Current);
            }
            paused=null;
        }
    }
}

internal static class CampaignAudit
{
    public static void Verify(string path,int level,int kills,int loot,int resume,int[] quests,CampaignAreas map)
    {
        var xp=new CampaignExperience(level);
        CampaignLedger? ledger=null;
        CampaignEvent? last=null;
        HashSet<int> paid=[],zones=[];
        Dictionary<int,CampaignEvent> interrupted=[],pending=[];
        HashSet<long> dead=[],taken=[];
        HashSet<string> areas=[];
        int returns=0;
        foreach(string line in File.ReadLines(path))
        {
            var e=JsonSerializer.Deserialize<CampaignEvent>(line)??throw new InvalidDataException("Missing event");
            if(last==null)
            {
                if(e.Event!="start" || e.Tick!=0 || e.Coins!=0 || string.IsNullOrEmpty(e.Hero))
                    throw new InvalidDataException("Invalid origin");
                ledger=new(e.Hero,xp);
            }
            else if(last.Event=="finish" || last.Hero!=e.Hero || e.Tick<last.Tick || e.Event=="start" ||
                last.Pos.Distance(e.Pos)>(e.Tick-last.Tick)*1.6+1)
                throw new InvalidDataException("Discontinuous character or position");
            if(e.Event is "kill" or "reward")
            {
                if(e.Event=="kill")
                {
                    if(e.Entry<=0 || e.Quest!=0 || !dead.Add(e.Source)) throw new InvalidDataException("Invalid kill");
                    xp.Kill(e.MobLevel);
                    if(map.Confirms(e))
                    {
                        areas.Add(e.Area);
                        zones.Add(e.Zone);
                    }
                }
                else
                {
                    if(!paid.Add(e.Quest)) throw new InvalidDataException("Duplicate reward");
                    xp.Reward(e.Quest);
                }
                ledger!.Credit(e.Hero,e.Tick,e.Source,e.MobLevel,e.Quest,e.Gain,xp);
            }
            else if(e.Gain!=0) throw new InvalidDataException("Unattributed XP");
            if(e.Event=="loot" && (!dead.Contains(e.Source) || !taken.Add(e.Source))) throw new InvalidDataException("Invalid loot");
            if(e.Event=="death" || e.Hp>100 || !float.IsFinite(e.Pos.X+e.Pos.Y+e.Pos.Z))
                throw new InvalidDataException("Invalid living state");
            if(e.Event=="interrupt" && e.Quest>0) interrupted[e.Quest]=e;
            if(e.Event=="resume")
            {
                if(!interrupted.Remove(e.Quest,out var prior) || paid.Contains(e.Quest) || e.Tick<=prior.Tick ||
                    e.Detail!=prior.Detail || e.Source<prior.Source || !pending.TryAdd(e.Quest,e))
                    throw new InvalidDataException("Invalid return");
            }
            if(e.Event=="progress")
            {
                if(!pending.Remove(e.Quest,out var before) || e.Tick<=before.Tick ||
                    before.Detail!=e.Detail || e.Source<=before.Source || paid.Contains(e.Quest))
                    throw new InvalidDataException("Unconfirmed progress");
                returns++;
            }
            if(e.Level!=xp.Level || e.Total!=xp.Total || e.Hp<=0 || e.Coins<0) throw new InvalidDataException("State mismatch");
            last=e;
        }
        ledger?.End();
        if(last?.Event!="finish" || ledger?.Kills!=kills || taken.Count!=loot || returns!=resume || !paid.SetEquals(quests) ||
            kills<2 || loot<2 || quests.Length>0 && (xp.Level!=30 || areas.Count<2 || zones.Count<2 || returns<1))
            throw new InvalidDataException("Incomplete campaign ledger");
    }
}

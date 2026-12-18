using System.Text.Json;

internal static class ManualSessionTests
{
    private static void Check(bool ok,string message)
    {
        if(!ok) throw new InvalidDataException("Manual F2: "+message);
    }

    private static string Row(int seq,int ms,int kind=0,int hp=96,int mp=41,int form=0,int cast=0,
        int success=0,int failed=0,int target=1,int combat=0,int deadTarget=0,int dead=0,int slots=10,int advice=0,int visible=1)=>
        string.Join(',',seq,ms,hp,mp,combat,dead,104,deadTarget==1?0:90,deadTarget,slots,cast,success,failed,
            24,form,visible,cast>0?1:0,0,kind,target,advice);

    private static string Save(params string[] rows)=>"\r\nF2ObserverDB = {\r\n"+
        string.Concat(rows.Select((r,i)=>$"\t\"{r}\", -- [{i+1}]\r\n"))+"}\r\n";

    private static JsonElement Read(params string[] rows)=>JsonSerializer.SerializeToElement(ManualSession.Analyze(Save(rows)));
    private static void Reject(string text)
    {
        try { ManualSession.Analyze(text); }
        catch(InvalidDataException e) { Check(!e.Message.Contains("private"),"no input in errors");return; }
        throw new InvalidDataException("Manual F2 accepted invalid input");
    }

    private static void CatAdvice()
    {
        string entry=Row(1,0,1,form:3),prior=Row(2,100,form:3,combat:1,advice:1822);
        string attack=Row(3,200,form:3,combat:1,success:3029);
        var battle=Read(entry,prior,attack,Row(4,300,combat:1,form:3,hp:66),
            Row(5,400,combat:1,form:3,hp:65,deadTarget:1));
        var decision=battle.GetProperty("catActions")[0];
        Check(decision.GetProperty("gate").GetString()=="different" &&
            decision.GetProperty("recommendation").GetInt32()==1822 && decision.GetProperty("spell").GetInt32()==3029 &&
            decision.GetProperty("minHp").GetInt32()==65 && decision.GetProperty("outcome").GetString()=="target_dead" &&
            battle.GetProperty("disagreements").GetInt32()==1,"pre-action cat disagreement followed to observed outcome");
        foreach(var (now,reason) in new[]{
            (Row(3,350,form:3,combat:1,success:1822),"same"),
            (Row(3,351,form:3,combat:1,success:1822),"gap"),
            (Row(4,200,form:3,combat:1,success:1822),"gap"),
            (Row(3,100,form:3,combat:1,success:1822),"simultaneous"),
            (Row(3,200,form:3,combat:1,success:1822,target:2),"target"),
            (Row(3,200,form:3,combat:1,success:1822,visible:0),"target"),
            (Row(3,200,form:1,combat:1,success:1822),"form"),
            (Row(3,200,form:3,combat:0,success:1822),"combat")})
        {
            var observed=Read(entry,prior,now).GetProperty("catActions")[0];
            Check(observed.GetProperty("gate").GetString()==reason,"cat "+reason);
            if(reason!="same") Check(observed.GetProperty("recommendation").ValueKind==JsonValueKind.Null,
                "no stale recommendation");
        }
        var later=Read(entry,prior,attack,Row(4,300,form:3,combat:1,success:1822));
        Check(later.GetProperty("catActions")[1].GetProperty("gate").GetString()=="abstain",
            "another action consumes previous suggestion");
        var changed=Read(entry,prior,Row(3,150,form:3,combat:1),Row(4,200,form:3,combat:1,success:1822));
        Check(changed.GetProperty("catActions")[0].GetProperty("gate").GetString()=="abstain",
            "most recent abstention invalidates previous suggestion");
        var shred=Read(entry,Row(2,100,form:3,combat:1,advice:9492),Row(3,150,form:3,combat:1,success:5221));
        Check(shred.GetProperty("catActions")[0].GetProperty("gate").GetString()=="different",
            "observed Shred despite unknown position");
        var other=Read(entry,prior,Row(3,150,form:3,combat:1,failed:1822),Row(4,200,form:3,combat:1,success:3029));
        Check(other.GetProperty("catActions")[0].GetProperty("gate").GetString()=="abstain",
            "failed attack cannot carry a recommendation");
        foreach(string bad in new[]{Row(2,100,advice:1082),Row(2,100,advice:2,form:3),
            Row(2,100,form:3,combat:1,advice:1822,visible:0),Row(2,100,form:3,combat:1,advice:5221),
            Row(2,100,form:3,combat:1,hp:69,advice:1822),Row(2,100,form:3,combat:1,advice:1079,deadTarget:1),
            Row(2,100,advice:5185,form:3),Row(2,100,advice:2,success:5177),Row(2,100,advice:2,mp:95)})
            Reject(Save(entry,bad));
    }

    private static void Defense()
    {
        string Row4(int seq,int ms,string extra,int fail=0,int start=0,int success=0)=>
            Row(seq,ms,seq==1?1:0,combat:1,failed:fail,cast:start,success:success)+
            ",0,0,0,0,0,0,0,0,0,0,400,0,"+extra;
        var begin=Row4(1,0,"0,0,0,0,0,0,0,0,0,0,0,0,1,1");
        var web=Row4(2,100,"8,2,3819,12023,0,2,1,0,0,0,0,4,1,1");
        var hint=Row4(3,200,"0,0,0,0,0,2,1,0,3,20549,0,5,1,1");
        var hit=Row4(4,250,"1,3,3809,0,23,2,1,0,0,0,0,7,1,1");
        var attempt=Row4(5,300,"0,0,0,0,0,2,1,0,0,0,0,7,1,1",start:20549);
        var fail=Row4(6,350,"11,0,0,20549,0,2,1,2,0,0,0,7,1,1",fail:20549);
        var report=Read(begin,web,hint,hit,attempt,fail);
        var defense=report.GetProperty("defense");
        Check(report.GetProperty("schema").GetInt32()==4 &&
            defense.GetProperty("observations").GetArrayLength()==6 &&
            defense.GetProperty("interruptions").GetInt32()==1 &&
            defense.GetProperty("incomingDamage").GetInt32()==23 &&
            defense.GetProperty("responses")[0].GetProperty("match").GetString()=="same",
            "control, damage, advice before attempt, interrupted cast");
        Check(Read(begin,web,hint,attempt).GetProperty("defense").GetProperty("responses").GetArrayLength()==0,
            "missing notification invalidates a prior suggestion");
        Reject(Save(begin[..^1]+"0"));
        var changed=Read(begin,web,hint,hit,attempt.Replace("20549","8939"));
        Check(changed.GetProperty("disagreements").GetInt32()==1 &&
            changed.GetProperty("defense").GetProperty("differences").GetInt32()==1,
            "different defense counted exactly once");
        var lost=Read(begin,web,hint,hit,attempt.Replace("5,300,","5,700,"));
        Check(lost.GetProperty("defense").GetProperty("responses").GetArrayLength()==0,"no pairing across gap");
        Reject(Save(begin,web.Replace("8,2,3819","8,2,16777216")));
        Reject(Save(begin,web.Replace("8,2,3819","8,2,0")));
        Reject(Save(begin,hint.Replace("3,20549","3,5487")));
        Reject(Save(begin,fail.Replace("1,2,0,0,0,7","1,0,0,0,0,7")));
        Reject(Save(begin,Row(2,20)));
    }

    internal static void Run()
    {
        CatAdvice();
        Defense();
        var entry3=Row(1,0,1,form:3)+",81,2,1,1,0,0,0,0,0,0,440,2";
        var bleed=Row(2,100,form:3,combat:1,advice:1822).Replace(",104,90,",",104,30,")+
            ",61,3,1,1,4000,501,0,0,0,5,120,3";
        var hit=Row(3,170,form:3,combat:1)+",21,4,8900,1,3200,431,3,1822,27,0,93,3";
        var success=Row(4,170,form:3,combat:1,success:1822)+",21,4,8900,1,3200,431,0,0,0,0,93,3";
        var data=Read(Row(1,0,1),Row(2,100,2),entry3,bleed,hit,success);
        Check(data.GetProperty("catActions")[0].GetProperty("gate").GetString()=="same" &&
            data.GetProperty("observations").GetArrayLength()==4,"flight risk and intervening damage");
        Check(data.GetProperty("bleedWindows")[0].GetProperty("impact").GetString()=="damage",
            "earlier same target damage");
        var miss=hit.Replace("3,1822,27","4,1822,0");
        Check(Read(entry3,bleed,miss,success).GetProperty("bleedWindows")[0].GetProperty("impact")
            .GetString()=="miss","success does not imply a hit");
        var tick=Row(5,340,form:3,combat:1)+",21,4,7000,1,3200,431,5,1822,14,0,79,1";
        var window=Read(entry3,bleed,hit,success,tick).GetProperty("bleedWindows")[0];
        Check(window.GetProperty("tickDamage").GetInt32()==14 &&
              window.GetProperty("whileLeaving").GetInt32()==14,"observed periodic damage on leaving");
        Check(Read(entry3,bleed,hit,success,tick.Replace("5,340,","5,700,"))
            .GetProperty("bleedWindows")[0].GetProperty("tickDamage").GetInt32()==0,"no projection across gap");
        Reject(Save(entry3,bleed.Replace("61,3,1,1","102,3,1,1")));
        Reject(Save(entry3,bleed,hit.Replace("3,1822,27","3,9999,27")));
        Reject(Save(entry3,Row(2,100)));
        string first=Row(1,0,1),attack=Row(2,250,cast:5179,mp:99);
        string cast=Row(3,250,cast:5179,mp:99);
        var result=Read(first,Row(2,100,advice:2),cast,Row(4,250,combat:1,success:5179),
            Row(5,450,combat:1,deadTarget:1),Row(6,500,2),first,Row(2,100,advice:1,hp:60),cast);
        Check(Read(first,Row(2,100,mp:75,slots:1,advice:3),cast).GetProperty("onsets")[0]
            .GetProperty("gate").GetString()=="bag_space","logged bag veto");
        Check(Read(first,Row(2,100),cast).GetProperty("disagreements").GetInt32()==0,
            "never infer an unrecorded veto from the previous vitals");
        var events=result.GetProperty("onsets");
        Check(result.GetProperty("segments").GetInt32()==2 && result.GetProperty("incomplete").GetInt32()==1,
            "segments and missing leave");
        Check(events.GetArrayLength()==2 && events[0].GetProperty("gate").GetString()=="low_mana" &&
            events[1].GetProperty("gate").GetString()=="low_health","only previous values decide");
        Check(events[0].GetProperty("outcome").GetString()=="target_dead" &&
            events[0].GetProperty("result").GetString()=="success","death seen, no attribution");
        Check(events[1].GetProperty("outcome").GetString()=="truncated","no inferred win");
        Check(events[0].GetProperty("castingBar").GetBoolean(),"visible UI associated by sample");
        foreach(var (before,now,reason) in new[]{
            (first,Row(2,251,cast:5179),"gap"),(first,Row(3,100,cast:5179),"gap"),
            (first,Row(2,0,cast:5179),"simultaneous"),(first,Row(2,150,cast:5179,target:2),"target"),
            (Row(1,0,1,form:3),Row(2,100,form:3,cast:5179),"form"),
            (Row(1,0,1,combat:1),attack,"already_in_combat"),(Row(1,0,1,mp:75,slots:1),attack,"abstain"),
            (Row(1,0,1,hp:85,mp:75),attack,"abstain"),(first,Row(2,100,cast:5185),"other_spell")})
            Check(Read(before,now).GetProperty("onsets")[0].GetProperty("gate").GetString()==reason,reason);
        foreach(var (after,reason) in new[]{
            (Row(3,501,hp:0,dead:1),"gap"),(Row(4,350,hp:0,dead:1),"gap"),
            (Row(3,400,target:2,deadTarget:1),"target_changed"),(Row(3,400,hp:0,dead:1),"player_dead"),
            (Row(3,400,2),"leave"),(first,"segment")})
            Check(Read(first,attack,after).GetProperty("onsets")[0].GetProperty("outcome").GetString()==reason,reason);
        var stop=Read(first,attack,Row(3,300,failed:5179,combat:1),Row(4,400),Row(5,600,dead:1,hp:0));
        Check(stop.GetProperty("onsets")[0].GetProperty("outcome").GetString()=="combat_end" &&
            stop.GetProperty("onsets")[0].GetProperty("result").GetString()=="failed","separate later encounter");
        var forms=Read(first,Row(2,100,success:5487,form:1),Row(3,200,success:6808,form:1),
            Row(4,300,success:768,form:3),Row(5,400,success:1822,form:3),Row(6,500,cast:5187),
            Row(7,600,success:5187));
        Check(forms.GetProperty("forms").GetArrayLength()==3 &&
            forms.GetProperty("onsets")[0].GetProperty("priorMana").ValueKind==JsonValueKind.Null &&
            forms.GetProperty("disagreements").GetInt32()==0,"bear, cat and healing events without energy as mana");
        var instant=forms.GetProperty("timeline")[3];
        Check(instant.GetProperty("spell").GetInt32()==1822 && instant.GetProperty("ms").GetInt32()==400 &&
            instant.GetProperty("eventKind").GetString()=="success" && instant.GetProperty("targetFrame").GetBoolean(),
            "instant cat attack observed on the UI clock without a cast start");
        Check(ManualSession.Analyze("F2ObserverDB={\""+first+"\"}")!=null,"compact numeric table");
        foreach(string bad in new[]{"",Save(),Save(attack),Save(first,attack,attack),Save(first,attack,Row(3,200)),
            Save(first,Row(2,10,cast:5176,failed:5176)),Save(first,Row(2,10,cast:9999)),Save(first,Row(2,10,hp:101)),
            Save(first,Row(2,10,target:3)),Save(first,Row(2,10,2),attack),Save(first+",0"),Save(first[..^2]),
            Save(first).Replace("[1]","[2]"),Save(first)+"print('private')",Save(first).Replace("104","private"),
            "F2ObserverDB = { [1] = loadstring('private') }"}) Reject(bad);
    }
}

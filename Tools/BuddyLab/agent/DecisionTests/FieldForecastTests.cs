using System.Text.Json;

internal static class FieldForecastTests
{
    private static void Check(bool ok,string why)
    {
        if(!ok) throw new InvalidDataException("Field forecast: "+why);
    }

    private static Snapshot Start(int hp=100)
    {
        var life=new Vital(100,100,[new(5176,5176,8,1500,30)],false,false,false,0,false,MaxHealth:100);
        var attacker=new Actor(2,11,new(8,0,0),Attacker:true,Hostile:true,Health:40);
        return new(1,1,new(),Stage.Unknown,Stage.Unknown,[attacker],new(),Hp:hp,Combat:true,Vitals:life,Work:[]);
    }

    private static Snapshot End(Snapshot s)=>s with {Seq=s.Seq+1,Time=s.Time+.1,Combat=false,
        Units=[s.Units[0] with {Attacker=false,Dead=true,OwnLoot=true,Health=0}]};

    private static JsonElement Read(FieldForecast replay)=>JsonSerializer.SerializeToElement(replay.Summary());

    internal static void Run()
    {
        var replay=new FieldForecast();
        var start=Start();
        replay.Observe(start,null);
        var pending=Read(replay);
        Check(pending.GetProperty("pending").GetBoolean(),"incomplete archive");
        var mid=start with {Seq=2,Time=1.1,Hp=75,Vitals=start.Vitals! with {Mana=80}};
        replay.Observe(mid,null);
        replay.Observe(End(mid) with {Hp=95},null);
        var summary=Read(replay);
        var dense=summary.GetProperty("dense");
        Check(summary.GetProperty("estimated").GetInt32()==1 && dense.GetProperty("count").GetInt32()==1,
            "one estimate per encounter");
        Check(dense.GetProperty("lossUnder").GetInt32()==1 && dense.GetProperty("meanLossError").GetDouble()==5 &&
            dense.GetProperty("meanManaError").GetDouble()==4,"accumulate observed drops across healing");
        Check(summary.GetProperty("crowdBlocks").GetInt32()==1 && start.Units.Length==1,"added attacker guard");

        var stress=new FieldForecast();
        foreach(int hp in new[]{56,54})
        {
            var s=Start(hp) with {Seq=100-hp,Time=100-hp};
            stress.Observe(s,null);
            stress.Observe(End(s) with {Time=s.Time+.5},null);
        }
        var result=Read(stress);
        Check(result.GetProperty("higherBlocks").GetInt32()==1 && result.GetProperty("lowerEases").GetInt32()==1 &&
            result.GetProperty("addedBlocks").GetInt32()==1,"damage and unexpected attacker cross HP floor");
        Check(result.GetProperty("sparse").GetProperty("count").GetInt32()==2,"gaps isolated");

        var hits=new FieldForecast();
        var ready=start with {Vitals=start.Vitals! with {Skills=[..start.Vitals.Skills,new(5185,5185,10,1500,30)]}};
        foreach(int hp in new[]{68,66,60})
        {
            var s=ready with {Seq=(100-hp)*10,Time=100-hp};
            hits.Observe(s,null);
            var hit=s with {Seq=s.Seq+1,Time=s.Time+(hp==60?.3:.1),Hp=hp};
            hits.Observe(hit,null);
            hits.Observe(End(hit),null);
        }
        var drops=Read(hits).GetProperty("drops");
        Check(drops.GetProperty("compared").GetInt32()==2 && drops.GetProperty("skipped").GetInt32()==1,
            "vary only consecutive, recent combat samples");
        Check(drops.GetProperty("lower").GetProperty("heal").GetInt32()==0 &&
            drops.GetProperty("observed").GetProperty("heal").GetInt32()==1 &&
            drops.GetProperty("higher").GetProperty("heal").GetInt32()==2,"observed pressure reaches recovery rule");

        var invalid=new FieldForecast();
        invalid.Observe(start with {Vitals=start.Vitals! with {MaxHealth=0}},null);
        invalid.Observe(mid,null);
        invalid.Observe(End(mid),null);
        Check(Read(invalid).GetProperty("estimated").GetInt32()==0,"do not infer absent health from later frame");
        var unknown=new FieldForecast();
        unknown.Observe(start,null);
        unknown.Observe(End(start) with {Units=[]},null);
        Check(Read(unknown).GetProperty("unresolved").GetInt32()==1,"disappearance is not a kill");
    }
}

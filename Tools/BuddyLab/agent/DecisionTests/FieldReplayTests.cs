using System.Text.Json;

internal static class FieldReplayTests
{
    private static void Check(bool value,string reason)
    {
        if(!value) throw new InvalidDataException(reason);
    }

    public static void Run()
    {
        var skill=new Ability(5176,5177,20,1700,30);
        var life=new Vital(60,100,[skill],false,false,false,0,false,MaxHealth:120);
        var enemy=new Actor(2,2955,new(29,0,0),Attacker:true,Hostile:true,Health:55);
        var start=new Snapshot(1,1,new(0,0,0),Stage.Absent,Stage.Absent,[enemy],new(),
            Hp:90,Mana:60,Vitals:life,Combat:true,Target:2,Journal:[],Work:[]);
        var act=new ActionPlan(Op.Cast,"test",Id:2,Spell:5177);
        var answer=new Answer(1,act,5);
        var receipt=new Receipt(1,act,"cast",1.31);
        string Row(Snapshot frame,Answer? reply=null,double? age=null,string mode="guard")=>
            JsonSerializer.Serialize(new {session="test",mode,frame,answer=reply,readMs=2,ageMs=age,effect="cast"});
        var next=start with {Seq=2,Time=1.24,Last=receipt};
        var first=FieldRow.Read(Row(start));
        var last=FieldRow.Read(Row(next,answer,250));
        Check(FieldReplay.Gate(first,last,0)=="ready","250 ms at inspection, not at receipt");
        Check(FieldReplay.Gate(first,last,.01)=="stale","postponed command");
        Check(FieldReplay.Gate(null,last,0)=="missingSource","lost source");
        Check(FieldReplay.Gate(first,FieldRow.Read(Row(next,answer,250,"auto")),0)=="boundary","mode change");
        Check(FieldReplay.Gate(first,FieldRow.Read(Row(next,answer with {Seq=3},250)),0)=="missingSource","wrong sequence");
        Check(FieldReplay.Gate(first,FieldRow.Read(Row(next,answer,5)),0)=="clock","impossible age");
        Check(FieldReplay.Gate(first,FieldRow.Read(Row(next with {Units=[]},answer,250)),0)=="stale","lost target");
        Check(FieldReplay.Gate(first,FieldRow.Read(Row(next with {Vitals=life with {Mana=10}},answer,250)),0)=="stale","mana");
        Check(FieldReplay.Gate(first,FieldRow.Read(Row(next,answer,null)),0)=="clock","missing age");
        Check(FieldReplay.Gate(first,FieldRow.Read(Row(next,answer,250).Replace("\"Blocked\":false,","")),0)=="incomplete","legacy defaults");
        Check(FieldReplay.Gate(first,FieldRow.Read(Row(next,answer,250).Replace("\"Ready\":true,","")),0)=="incomplete","missing readiness");
        Check(FieldReplay.Linked(last) && !FieldReplay.Linked(FieldRow.Read(Row(next,answer with {Action=act with {Spell=77}},250))),
            "a repeated or different receipt is not the result");
        Check(FieldBook.Check(start,act)=="candidate","observed candidate");
        Check(FieldBook.Check(start with {Units=[enemy with {Sight=false}]},act)=="sight","line of sight");
        Check(FieldBook.Check(start with {Units=[enemy with {Pos=new(31,0,0)}]},act)=="range","yards");
        Check(FieldBook.Check(start with {Moving=true},act)=="moving","casting while moving");
        Check(FieldBook.Check(start with {Vitals=life with {Gcd=true}},act)=="cooldown","gcd");
        var audit=new FieldReplay();
        for(int i=1;i<=6;i++)
        {
            var s=start with {Seq=i,Time=i*.1};
            audit.Add(FieldRow.Read(Row(s,i==1?null:answer with {Seq=i-1},i==1?null:120)));
        }
        Check(audit.Ready==5 && audit.Removed==1 && audit.Lost==1 && audit.Delayed==0,"drop one inspection and next source");
        Console.WriteLine("F1 replay checks passed");
    }
}

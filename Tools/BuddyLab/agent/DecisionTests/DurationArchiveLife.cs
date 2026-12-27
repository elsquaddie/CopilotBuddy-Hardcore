using System.Text.Json;

internal static partial class DurationArchive
{
    // Opening is immutable. The only evolving data belong to the result.
    // A dead unit without OwnLoot, a disappearance, even XP on its own,
    // cannot certify the selected creature's death on the player's account.
    private sealed class Life(string session,string owner,string version,Snapshot source,DurationInput input,
        Snapshot issued,Receipt shot,string episode)
    {
        private int minHp=issued.Hp,mana=issued.Mana,adds;
        private double through=shot.At,seenAt=shot.At,lastBusy=shot.At;
        private double? unowned;
        private bool contact;
        private Point before=issued.Pos;

        internal bool OwnBody(JsonElement frame)=>frame.GetProperty("Units").EnumerateArray().Any(a=>
            a.GetProperty("Id").GetUInt64()==shot.Command.Id && a.GetProperty("Entry").GetInt32()==input.Entry &&
            a.GetProperty("Dead").GetBoolean() && a.TryGetProperty("OwnLoot",out var own) && own.GetBoolean());

        internal string? Step(JsonElement f,JsonElement answer,JsonElement row,string observedVersion)
        {
            if(observedVersion!="unknown" && observedVersion!=version) return "version-change";
            if(f.GetProperty("Map").GetInt32()!=source.Map) return "map-change";
            if(f.TryGetProperty("LinkRecovering",out var recovering) && recovering.GetBoolean()) return "link-gap";
            var position=f.GetProperty("Pos").Deserialize<Point>();
            if(position.Distance(before)>20) return "position-gap";
            before=position;
            var at=f.GetProperty("Time").GetDouble();
            if(at<shot.At) return "clock-overlap";
            through=at;
            minHp=Math.Min(minHp,f.GetProperty("Hp").GetInt32());
            mana=f.GetProperty("Mana").GetInt32();
            if(minHp==0 || f.GetProperty("Dead").GetBoolean()) return "death";
            int extra=0;
            JsonElement target=default;
            foreach(var a in f.GetProperty("Units").EnumerateArray())
            {
                if(a.GetProperty("Id").GetUInt64()==shot.Command.Id) target=a;
                else if(a.GetProperty("Attacker").GetBoolean() && !a.GetProperty("Dead").GetBoolean()) extra++;
            }
            adds=Math.Max(adds,extra);
            if(target.ValueKind==JsonValueKind.Object)
            {
                seenAt=at;
                if(target.GetProperty("Entry").GetInt32()!=input.Entry) return "identity-change";
                if(target.GetProperty("Dead").GetBoolean())
                {
                    if(target.TryGetProperty("OwnLoot",out var own) && own.GetBoolean() && at>shot.At) return "kill";
                    unowned??=at;
                }
                else
                {
                    if(unowned!=null) return "unconfirmed-body";
                    contact|=target.GetProperty("Attacker").GetBoolean();
                }
            }
            if(unowned!=null && at-unowned>=1) return "unconfirmed-body";
            if(at-seenAt>1) return unowned!=null?"unconfirmed-body":"target-lost";
            if(answer.ValueKind==JsonValueKind.Object && answer.GetProperty("Action").GetProperty("Op").ValueEquals("Escape"))
            {
                var r=FieldRow.Read(row.GetRawText());
                if(FieldReplay.Linked(r) && r.Frame.Last is {Issued:true,Command.Op:Op.Escape}) return "escape-issued";
            }
            if(f.GetProperty("Combat").GetBoolean() || f.GetProperty("Casting").GetBoolean() || extra>0) lastBusy=at;
            if(at-lastBusy>5) return contact?"combat-ended":"no-contact";
            return at-shot.At>=120?"window-limit":null;
        }

        internal DurationRow Finish(string reason)
        {
            var end=reason switch
            {
                "kill" or "death"=>reason,
                "manual-stop"=>"manual",
                "escape-issued"=>"escape",
                "unmarked-eof" or "end-marker"=>"cut",
                "time-gap" or "link-gap" or "clock-overlap" or "clock-reset" or "position-gap"=>"gap",
                _=>"unknown"
            };
            double observed=through-shot.At;
            var result=new DurationResult(end,end=="kill"?observed:null,observed,minHp,mana,adds,
                end!="kill",end=="kill"?null:reason);
            return new(session,owner,version,"archive",source.Seq,source.Time,input,result,episode,issued.Seq,shot.At);
        }
    }
}

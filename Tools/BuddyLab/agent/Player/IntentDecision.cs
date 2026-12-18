internal enum IntentKind { Quest, Cache, Defend, Recover, Loot, Review, Wait, Stop }
internal sealed record IntentChoice(IntentKind Kind,ulong Target=0);
internal sealed record QuestOffer(int Quest,int Map,double Cost,bool Reachable=true);

// Never an executable command. Success is judged from a later observation.
internal sealed record IntentDecision(int Quest,QuestStep? Step,IntentChoice Choice,
    string Reason,double ReviewAt)
{
    public string Success=>Choice.Kind switch
    {
        IntentKind.Quest when Step?.Key=="turn-in"=>"reward_in_history",
        IntentKind.Quest=>"objective_credit_or_ready",
        IntentKind.Defend=>"combat_clear",
        IntentKind.Recover=>"vitals_restored",
        IntentKind.Loot or IntentKind.Cache=>"source_and_inventory_update",
        IntentKind.Stop=>"terminal",
        _=>"fresh_evidence"
    };
}

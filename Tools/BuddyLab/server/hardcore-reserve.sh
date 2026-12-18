#!/bin/bash
# A stopped world may bootstrap its slots once. While running, the server is
# the sole writer of the roster. The reader must never replace a character.
prepare_slots() {
    local state=$run/core/hardcore roster ids previous
    [[ $variant == playerbots && $profile == hardcore && $base == /opt/buddylab/playerbots ]]
    if [[ ! -s "$state/roster" ]]; then
        roster=$(sql -BN -e "SELECT DISTINCT c.guid FROM acore_playerbots.playerbots_random_bots r
            JOIN acore_characters.characters c ON c.guid=r.bot JOIN acore_auth.account a ON a.id=c.account
            WHERE r.owner=0 AND r.event='add' AND r.value=1 AND a.username LIKE 'labpb%'
            ORDER BY c.guid")
        if [[ -s $run/hardcore.roster && $(<"$run/hardcore.roster") != "$roster" ]]; then
            echo 'The starting roster differs from the previous run.' >&2
            return 1
        fi
    else
        roster=$(<"$state/roster")
    fi
    local count candidate extra=0
    count=$(wc -l <<<"$roster")
    [[ $count -ge 5 && $count -le $campaign_slots && $(grep -Ec '^[1-9][0-9]*$' <<<"$roster") == "$count" ]] || return 1
    # Keep slot order across restarts. Expand only in this stopped, local
    # realm, from pristine characters with no prior attempt or retirement.
    if (( count < campaign_slots )); then
        while read -r candidate; do
            [[ $candidate =~ ^[1-9][0-9]*$ ]] || return 1
            if grep -qx "$candidate" <<<"$roster" || [[ -e "$state/retired-$candidate" || -e "$state/goal-$candidate" ]]; then
                continue
            fi
            if [[ -s "$state/attempts.tsv" ]] && awk -v id="$candidate" '$3==id || $4==id {seen=1} END {exit !seen}' "$state/attempts.tsv"; then
                continue
            fi
            roster+=$'\n'"$candidate"
            extra=$((extra+1))
            (( count + extra < campaign_slots )) || break
        done < <(sql -BN -e "SELECT c.guid FROM acore_characters.characters c
            JOIN acore_auth.account a ON a.id=c.account
            WHERE a.username LIKE 'labpb%' AND c.class=11 AND c.level=1 AND c.xp=0
              AND c.totaltime=0 AND c.money=0 AND c.online=0 AND c.health>0 AND c.death_expire_time=0
              AND c.deleteDate IS NULL
            ORDER BY ROW_NUMBER() OVER (PARTITION BY c.race ORDER BY c.guid),c.race DESC,c.guid")
    fi
    [[ $(sort -u <<<"$roster" | wc -l) == "$campaign_slots" ]] || return 1
    ids=$(paste -sd, <<<"$roster")
    [[ $(sql -BN -e "SELECT COUNT(*) FROM acore_characters.characters c
        JOIN acore_auth.account a ON a.id=c.account WHERE a.username LIKE 'labpb%'
        AND c.guid IN ($ids) AND c.class<>6;") == "$campaign_slots" ]] || return 1
    for previous in $roster; do
        if [[ -f "$state/retired-$previous" ]]; then
            grep -Eq "\"guid\":$previous,.*\"event\":\"death\"" "$state/events.jsonl" || return 1
        fi
    done
    if [[ ! -s "$state/roster" || $extra -gt 0 ]]; then
        if [[ -s "$state/roster" ]]; then
            cp -p "$state/roster" "$state/roster.before-expansion-$(date +%s)"
        fi
        printf '%s\n' "$roster" >"$state/roster.next"
        chown "$user:$user" "$state/roster.next"
        mv -T "$state/roster.next" "$state/roster"
    fi
    sql -BN -e "SELECT c.guid,c.name FROM acore_characters.characters c
        JOIN acore_auth.account a ON a.id=c.account WHERE a.username LIKE 'labpb%';" >"$run/hardcore.names"
    python3 -B "$(dirname "$0")/hardcore_memory.py" "$state"
    chown "$user:$user" "$state/risk.tsv"
}
